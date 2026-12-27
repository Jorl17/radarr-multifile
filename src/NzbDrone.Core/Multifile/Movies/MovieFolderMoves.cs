using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NLog;
using NzbDrone.Common.Disk;
using NzbDrone.Common.Extensions;
using NzbDrone.Core.MediaFiles;
using NzbDrone.Core.Movies;
using NzbDrone.Core.Multifile.Files;
using NzbDrone.Core.Multifile.Storage;

namespace NzbDrone.Core.Multifile.Movies
{
    public interface IMovieFolderMoves
    {
        /// <summary>
        /// Lock the movie for a move of its folder. Throw when its path changed since the
        /// request, when an import is still open, when the disk of the destination is not
        /// mounted, or when a file has the same name in both folders.
        /// </summary>
        IDisposable Start(Movie movie, string sourcePath, string destinationPath);

        /// <summary>
        /// Lock movies whose path a person changes without moving the files. Throw when a
        /// move, import or scan of one of them is running.
        /// </summary>
        IDisposable LockPaths(IEnumerable<int> movieIds);

        /// <summary>
        /// Return whether a movie whose folder is missing can still have files. That is the
        /// case when the app knows files of the movie, also when a scan did not find them,
        /// or when the disk of its library folder is not mounted.
        /// </summary>
        bool CanHaveFiles(Movie movie, string missingPath);

        /// <summary>
        /// Correct the path of each movie whose folder was moving when the app ended. Return
        /// the ids of the movies whose move is still open.
        /// </summary>
        List<int> RecoverAll();

        /// <summary>
        /// Correct the path of one movie. Return false when we cannot find its files, for
        /// example because a disk is not mounted. Call this with the lock of the movie.
        /// </summary>
        bool Recover(int movieId);
    }

    public class MovieFolderMoves : IMovieFolderMoves
    {
        private static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(5);

        private readonly IMediaFileRepository _mediaFileRepository;
        private readonly IMultifileFileRepository _multifileFileRepository;
        private readonly IMultifileStateRepository _stateRepository;
        private readonly IReplacementOperations _operations;
        private readonly IMovieLibraryFolders _libraryFolders;
        private readonly IFolderMoves _folderMoves;
        private readonly IMovieRepository _movieRepository;
        private readonly IDiskProvider _diskProvider;
        private readonly IOwnerLocks _ownerLocks;
        private readonly Logger _logger;

        public MovieFolderMoves(IMediaFileRepository mediaFileRepository,
                                IMultifileFileRepository multifileFileRepository,
                                IMultifileStateRepository stateRepository,
                                IReplacementOperations operations,
                                IMovieLibraryFolders libraryFolders,
                                IFolderMoves folderMoves,
                                IMovieRepository movieRepository,
                                IDiskProvider diskProvider,
                                IOwnerLocks ownerLocks,
                                Logger logger)
        {
            _mediaFileRepository = mediaFileRepository;
            _multifileFileRepository = multifileFileRepository;
            _stateRepository = stateRepository;
            _operations = operations;
            _libraryFolders = libraryFolders;
            _folderMoves = folderMoves;
            _movieRepository = movieRepository;
            _diskProvider = diskProvider;
            _ownerLocks = ownerLocks;
            _logger = logger;
        }

        public IDisposable Start(Movie movie, string sourcePath, string destinationPath)
        {
            var ownerLock = _ownerLocks.Enter(movie.Id);

            try
            {
                RefuseOtherPath(movie, sourcePath, destinationPath);

                if (_operations.HasUnfinished(sourcePath))
                {
                    throw new IOException($"An import into '{sourcePath}' is not finished");
                }

                _libraryFolders.EnsureAvailable(movie, sourcePath);

                if (!_libraryFolders.CanReceive(movie, destinationPath))
                {
                    throw new IOException($"None of the known files is in the library folder of '{destinationPath}'. Check that its disk is mounted");
                }

                RefuseEqualNames(sourcePath, destinationPath);

                var folderMove = _folderMoves.Start(movie.Id, sourcePath, destinationPath, path => SavePath(movie.Id, path));

                return new DisposableAction(() =>
                {
                    using (ownerLock)
                    {
                        folderMove.Dispose();
                    }
                });
            }
            catch
            {
                ownerLock.Dispose();
                throw;
            }
        }

        public IDisposable LockPaths(IEnumerable<int> movieIds)
        {
            var locks = new Stack<IDisposable>();
            var release = new DisposableAction(() =>
            {
                while (locks.TryPop(out var ownerLock))
                {
                    ownerLock.Dispose();
                }
            });

            foreach (var movieId in movieIds.OrderBy(id => id))
            {
                var ownerLock = _ownerLocks.TryEnter(movieId, LockTimeout);

                if (ownerLock == null)
                {
                    release.Dispose();
                    throw new MultifileConflictException("A move, import or scan of this movie is running. Try again when it has finished");
                }

                locks.Push(ownerLock);
            }

            return release;
        }

        public bool CanHaveFiles(Movie movie, string missingPath)
        {
            return _mediaFileRepository.GetFilesByMovie(movie.Id).Any() ||
                   _multifileFileRepository.GetByOwner(movie.Id).Any() ||
                   _stateRepository.GetVanishedFiles(movie.Id).Any() ||
                   !_libraryFolders.CanReceive(movie, missingPath);
        }

        public List<int> RecoverAll()
        {
            foreach (var movieId in _folderMoves.GetOpenOwnerIds())
            {
                try
                {
                    using (_ownerLocks.Enter(movieId))
                    {
                        Recover(movieId);
                    }
                }
                catch (Exception e)
                {
                    _logger.Error(e, "Unable to finish the move of the folder of movie {0}. We try again before its next scan or import", movieId);
                }
            }

            return _folderMoves.GetOpenOwnerIds();
        }

        public bool Recover(int movieId)
        {
            var movie = _movieRepository.Find(movieId);

            return movie == null || _folderMoves.Recover(movieId, movie.Path, path => SavePath(movieId, path));
        }

        private void SavePath(int movieId, string path)
        {
            var movie = _movieRepository.Get(movieId);

            movie.Path = path;
            _movieRepository.SetFields(movie, m => m.Path);
        }

        private void RefuseOtherPath(Movie movie, string sourcePath, string destinationPath)
        {
            var path = _movieRepository.Get(movie.Id).Path;

            // A client of the API can save the new path before the files are there.
            var isSavedTooEarly = path == destinationPath && !_diskProvider.FolderExists(destinationPath);

            if (path != sourcePath && !isSavedTooEarly)
            {
                throw new IOException($"The files of '{movie}' are in '{path}' now, not in '{sourcePath}'");
            }
        }

        private void RefuseEqualNames(string sourcePath, string destinationPath)
        {
            if (!_diskProvider.FolderExists(destinationPath) || IsSameFolder(sourcePath, destinationPath))
            {
                return;
            }

            var names = _diskProvider.GetFiles(sourcePath, true)
                .Select(sourcePath.GetRelativePath)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var equalName = _diskProvider.GetFiles(destinationPath, true)
                .Select(destinationPath.GetRelativePath)
                .FirstOrDefault(names.Contains);

            if (equalName != null)
            {
                throw new IOException($"'{equalName}' exists in both folders");
            }
        }

        /// <summary>
        /// Return whether the paths differ only in upper and lower case and lead to one
        /// folder, as on a disk that does not distinguish them.
        /// </summary>
        private bool IsSameFolder(string sourcePath, string destinationPath)
        {
            if (!sourcePath.PathEquals(destinationPath, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var folders = _diskProvider.GetDirectories(Path.GetDirectoryName(destinationPath));

            return folders.Count(f => f.PathEquals(destinationPath, StringComparison.OrdinalIgnoreCase)) == 1;
        }
    }
}
