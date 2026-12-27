using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NLog;
using NzbDrone.Common;
using NzbDrone.Core.MediaFiles.MediaInfo;
using NzbDrone.Core.Movies;
using NzbDrone.Core.Multifile.Files;
using NzbDrone.Core.Multifile.Storage;

namespace NzbDrone.Core.Multifile.Movies
{
    public interface IMovieScans
    {
        /// <summary>Lock the movie for a scan and finish interrupted imports.</summary>
        MovieScan Start(Movie movie);
    }

    public class MovieScans : IMovieScans
    {
        private readonly IMovieRepository _movieRepository;
        private readonly IMovieVersionReader _versionReader;
        private readonly IVersionFiles _versionFiles;
        private readonly IFileDeletions _fileDeletions;
        private readonly IMultifileFileRepository _multifileFileRepository;
        private readonly IMultifileStateRepository _stateRepository;
        private readonly IMovieReconciler _reconciler;
        private readonly IMovieExtraFiles _extraFiles;
        private readonly IFirstScan _firstScan;
        private readonly IVideoFileInfoReader _videoFileInfoReader;
        private readonly IOwnerLocks _ownerLocks;
        private readonly Logger _logger;

        public MovieScans(IMovieRepository movieRepository,
                          IMovieVersionReader versionReader,
                          IVersionFiles versionFiles,
                          IFileDeletions fileDeletions,
                          IMultifileFileRepository multifileFileRepository,
                          IMultifileStateRepository stateRepository,
                          IMovieReconciler reconciler,
                          IMovieExtraFiles extraFiles,
                          IFirstScan firstScan,
                          IVideoFileInfoReader videoFileInfoReader,
                          IOwnerLocks ownerLocks,
                          Logger logger)
        {
            _movieRepository = movieRepository;
            _versionReader = versionReader;
            _versionFiles = versionFiles;
            _fileDeletions = fileDeletions;
            _multifileFileRepository = multifileFileRepository;
            _stateRepository = stateRepository;
            _reconciler = reconciler;
            _extraFiles = extraFiles;
            _firstScan = firstScan;
            _videoFileInfoReader = videoFileInfoReader;
            _ownerLocks = ownerLocks;
            _logger = logger;
        }

        public MovieScan Start(Movie movie)
        {
            var ownerLock = _ownerLocks.Enter(movie.Id);

            try
            {
                _reconciler.Reconcile(movie.Id);

                if (_movieRepository.Get(movie.Id).Path != movie.Path)
                {
                    throw new OwnerNotReadyException("Its folder changed after the scan was requested");
                }

                RestoreBackups(movie);

                return new MovieScan(this, movie, ownerLock, true);
            }
            catch (OwnerNotReadyException e)
            {
                _logger.Warn("Skipping the scan of '{0}'. {1}", movie, e.Message);

                return new MovieScan(this, movie, ownerLock, false);
            }
            catch
            {
                ownerLock.Dispose();
                throw;
            }
        }

        private void RestoreBackups(Movie movie)
        {
            if (!Directory.Exists(movie.Path))
            {
                return;
            }

            List<string> files;

            try
            {
                files = _versionFiles.ReadFiles(movie.Path);
            }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException)
            {
                // The scan reads the files again and skips the movie with a warning.
                _logger.Debug(e, "Unable to look for unfinished renames in '{0}'", movie.Path);
                return;
            }

            _fileDeletions.RestoreNames(files);
        }

        internal bool TryAddKnownFiles(Movie movie, List<string> videosOnDisk)
        {
            List<string> filesOnDisk;

            try
            {
                filesOnDisk = _versionFiles.ReadFiles(movie.Path);
            }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException)
            {
                _logger.Warn(e, "Skipping the scan of '{0}', because we cannot read every folder in '{1}'", movie, movie.Path);

                return false;
            }

            var knownPaths = _versionReader.GetVersions(movie).Select(v => v.RelativePath)
                .Concat(_stateRepository.GetVanishedFiles(movie.Id).Values.Select(f => f.RelativePath))
                .Select(relativePath => Path.Combine(movie.Path, relativePath))
                .ToHashSet(PathEqualityComparer.Instance);

            var listedPaths = videosOnDisk.ToHashSet(PathEqualityComparer.Instance);

            videosOnDisk.AddRange(filesOnDisk.Where(path => knownPaths.Contains(path) && !listedPaths.Contains(path)));

            return true;
        }

        internal void StoreMissingFiles(Movie movie, List<string> videosOnDisk)
        {
            var paths = videosOnDisk.ToHashSet(PathEqualityComparer.Instance);

            foreach (var version in _versionReader.GetVersions(movie))
            {
                var path = Path.Combine(movie.Path, version.RelativePath);

                if (!paths.Contains(path))
                {
                    StoreVanishedFile(movie, version);
                    _multifileFileRepository.DeleteByPath(movie.Id, version.RelativePath);
                }
                else if (version.StoredFile != null)
                {
                    UpdateChangedFile(path, version);
                }
            }
        }

        internal void Promote(Movie movie)
        {
            _reconciler.Reconcile(movie.Id);
        }

        internal List<string> WithoutStoredFiles(Movie movie, List<string> paths)
        {
            var storedPaths = _multifileFileRepository.GetByOwner(movie.Id)
                .Select(f => Path.Combine(movie.Path, f.RelativePath))
                .ToHashSet(PathEqualityComparer.Instance);

            return paths.Where(p => !storedPaths.Contains(p)).ToList();
        }

        internal void Complete(Movie movie)
        {
            _extraFiles.CorrectLinks(movie.Id);
            _firstScan.MarkScanned(movie.Id);
        }

        private void StoreVanishedFile(Movie movie, MovieVersion version)
        {
            var isKnown = _stateRepository.GetVanishedFiles(movie.Id).Values
                .Any(v => v.Size == version.Size && RelativePaths.AreSame(v.RelativePath, version.RelativePath));

            if (isKnown)
            {
                return;
            }

            _logger.Info("'{0}' disappeared from the disk. We do not search for '{1}' until the file returns or somebody picks a release", version.RelativePath, movie);

            _stateRepository.AddVanishedFile(movie.Id, new VanishedFile
            {
                RelativePath = version.RelativePath,
                Size = version.Size,
                Noticed = DateTime.UtcNow
            });
        }

        /// <summary>
        /// Another program changed the file, so it is not the file that we imported
        /// any more and we keep it.
        /// </summary>
        private void UpdateChangedFile(string path, MovieVersion version)
        {
            var size = new FileInfo(path).Length;

            if (size == version.StoredFile.Size)
            {
                return;
            }

            _multifileFileRepository.RemoveMarks(version.StoredFile);
            version.StoredFile.Size = size;
            version.StoredFile.MediaInfo = _videoFileInfoReader.GetMediaInfo(path);
            _multifileFileRepository.Update(version.StoredFile);
        }
    }

    /// <summary>One scan of a movie folder. Dispose it to release the lock of the movie.</summary>
    public sealed class MovieScan : IDisposable
    {
        private readonly MovieScans _scans;
        private readonly Movie _movie;
        private readonly IDisposable _ownerLock;

        public MovieScan(MovieScans scans, Movie movie, IDisposable ownerLock, bool isReady)
        {
            _scans = scans;
            _movie = movie;
            _ownerLock = ownerLock;
            IsReady = isReady;
        }

        /// <summary>False when an earlier import is still open. Then we must not change any row.</summary>
        public bool IsReady { get; }

        /// <summary>
        /// Add the files on the disk that we know and that the filter for extras removed.
        /// For example, a file with the release group "Other" has the name of an extra. We
        /// also know a file that was missing before. Return false when we cannot read a
        /// folder. Then the scan must not change any row.
        /// </summary>
        public bool TryAddKnownFiles(List<string> videosOnDisk)
        {
            return _scans.TryAddKnownFiles(_movie, videosOnDisk);
        }

        /// <summary>
        /// Remember the files that disappeared from the disk. Call this before the
        /// official cleanup deletes their rows.
        /// </summary>
        public void StoreMissingFiles(List<string> videosOnDisk)
        {
            _scans.StoreMissingFiles(_movie, videosOnDisk);
        }

        /// <summary>Make an extra version the main file when the main file disappeared.</summary>
        public void Promote()
        {
            _scans.Promote(_movie);
        }

        public List<string> WithoutStoredFiles(List<string> paths)
        {
            return _scans.WithoutStoredFiles(_movie, paths);
        }

        public void Complete()
        {
            _scans.Complete(_movie);
        }

        public void Dispose()
        {
            _ownerLock.Dispose();
        }
    }
}
