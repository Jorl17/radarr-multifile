using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using NLog;
using NzbDrone.Common.Extensions;
using NzbDrone.Core.Exceptions;
using NzbDrone.Core.MediaFiles;
using NzbDrone.Core.Movies;
using NzbDrone.Core.Multifile.Files;
using NzbDrone.Core.Multifile.Storage;

namespace NzbDrone.Core.Multifile.Movies
{
    public interface IMovieVersionDeletions
    {
        /// <summary>
        /// Lock the movie before a person's delete of its main file, and find the
        /// extra files that belong to that file. Throw when the movie, the row or the
        /// file on disk is not the same any more as in the request.
        /// </summary>
        MovieVersionDeletion Start(Movie movie, MovieFile movieFile);

        /// <summary>Delete an extra version on behalf of a person.</summary>
        void DeleteExtraVersion(Movie movie, MovieVersion version);
    }

    public class MovieVersionDeletions : IMovieVersionDeletions
    {
        private readonly IMovieRepository _movieRepository;
        private readonly IMediaFileRepository _mediaFileRepository;
        private readonly IMultifileFileRepository _multifileFileRepository;
        private readonly IMovieReconciler _reconciler;
        private readonly IMovieExtraFiles _extraFiles;
        private readonly IRecycleBinProvider _recycleBinProvider;
        private readonly IRecycleBinPaths _recycleBinPaths;
        private readonly IFileDeletions _fileDeletions;
        private readonly IVersionFiles _versionFiles;
        private readonly IOwnerLocks _ownerLocks;
        private readonly Logger _logger;

        public MovieVersionDeletions(IMovieRepository movieRepository,
                                     IMediaFileRepository mediaFileRepository,
                                     IMultifileFileRepository multifileFileRepository,
                                     IMovieReconciler reconciler,
                                     IMovieExtraFiles extraFiles,
                                     IRecycleBinProvider recycleBinProvider,
                                     IRecycleBinPaths recycleBinPaths,
                                     IFileDeletions fileDeletions,
                                     IVersionFiles versionFiles,
                                     IOwnerLocks ownerLocks,
                                     Logger logger)
        {
            _movieRepository = movieRepository;
            _mediaFileRepository = mediaFileRepository;
            _multifileFileRepository = multifileFileRepository;
            _reconciler = reconciler;
            _extraFiles = extraFiles;
            _recycleBinProvider = recycleBinProvider;
            _recycleBinPaths = recycleBinPaths;
            _fileDeletions = fileDeletions;
            _versionFiles = versionFiles;
            _ownerLocks = ownerLocks;
            _logger = logger;
        }

        public MovieVersionDeletion Start(Movie movie, MovieFile movieFile)
        {
            if (movieFile.MovieId != movie.Id)
            {
                throw new MultifileConflictException($"'{movieFile.RelativePath}' is a file of another movie");
            }

            return Start(movie, movieFile.RelativePath, movieFile.Size, () =>
            {
                var currentFile = _mediaFileRepository.Find(movieFile.Id);

                return currentFile != null &&
                       currentFile.MovieId == movie.Id &&
                       currentFile.Size == movieFile.Size &&
                       RelativePaths.AreSame(currentFile.RelativePath, movieFile.RelativePath);
            });
        }

        private MovieVersionDeletion Start(Movie movie, string relativePath, long size, Func<bool> hasSameRow)
        {
            if (_recycleBinPaths.IsUnavailable)
            {
                throw new MultifileConflictException("The recycle bin is not available. Check that its disk is mounted. To use an emptied folder, remove its path from the media management settings, save, and enter it again");
            }

            var ownerLock = _ownerLocks.Enter(movie.Id);

            try
            {
                var path = Path.Combine(movie.Path, relativePath);

                if (_movieRepository.Get(movie.Id).Path != movie.Path || !hasSameRow() || (_versionFiles.EntryExists(path) && !_versionFiles.HasSize(path, size)))
                {
                    throw new MultifileConflictException($"'{relativePath}' is not the same file any more. Reload the page and scan the movie");
                }

                var extraPaths = _extraFiles.FindFor(movie, new List<string> { relativePath });

                return new MovieVersionDeletion(() => _fileDeletions.TryRecycle(movie.Path, relativePath, size), () => Complete(movie, relativePath, extraPaths), ownerLock);
            }
            catch
            {
                ownerLock.Dispose();
                throw;
            }
        }

        public void DeleteExtraVersion(Movie movie, MovieVersion version)
        {
            using var deletion = Start(movie, version.RelativePath, version.Size, () => true);

            var path = Path.Combine(movie.Path, version.RelativePath);

            if (_versionFiles.EntryExists(path))
            {
                _logger.Info("Deleting extra version: {0}", path);

                try
                {
                    if (!deletion.TryRecycle())
                    {
                        _recycleBinProvider.DeleteFile(path, Path.GetDirectoryName(movie.Path).GetRelativePath(Path.GetDirectoryName(path)));
                    }
                }
                catch (Exception e) when (e is not MultifileConflictException)
                {
                    _logger.Error(e, "Unable to delete '{0}'", path);
                    throw new NzbDroneClientException(HttpStatusCode.InternalServerError, "Unable to delete the file");
                }
            }

            deletion.Complete();
        }

        private void Complete(Movie movie, string relativePath, List<string> extraPaths)
        {
            _multifileFileRepository.DeleteByPath(movie.Id, relativePath);
            _extraFiles.Recycle(movie, extraPaths);

            try
            {
                _reconciler.Reconcile(movie.Id);
            }
            catch (OwnerNotReadyException e)
            {
                _logger.Warn(e.Message);
            }
        }
    }

    public sealed class MovieVersionDeletion : IDisposable
    {
        private readonly Func<bool> _tryRecycle;
        private readonly Action _complete;
        private readonly IDisposable _ownerLock;

        public MovieVersionDeletion(Func<bool> tryRecycle, Action complete, IDisposable ownerLock)
        {
            _tryRecycle = tryRecycle;
            _complete = complete;
            _ownerLock = ownerLock;
        }

        /// <summary>Move the video to the recycle bin. Return false when no recycle bin is set.</summary>
        public bool TryRecycle()
        {
            return _tryRecycle();
        }

        /// <summary>
        /// Remove our row and the extra files, and make an extra version the main
        /// file when there is one. Call this after the video was deleted.
        /// </summary>
        public void Complete()
        {
            _complete();
        }

        public void Dispose()
        {
            _ownerLock.Dispose();
        }
    }
}
