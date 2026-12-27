using System;
using System.IO;
using System.Linq;
using NLog;
using NzbDrone.Core.Movies;
using NzbDrone.Core.Multifile.Copies;
using NzbDrone.Core.Multifile.Files;
using NzbDrone.Core.Multifile.Storage;

namespace NzbDrone.Core.Multifile.Movies
{
    /// <summary>The changes that a person makes to a file. We change rows here, and only Delete changes the disk.</summary>
    public interface IMovieVersionEditor
    {
        void SetKeep(int movieId, string relativePath, bool keep, long? expectedSize = null);

        /// <summary>Set the copy of a file, or use the picture size again with null. This does not change Keep.</summary>
        void SetCopy(int movieId, string relativePath, int? copyId);

        /// <summary>Delete an extra version. Throw when it is not the file any more that the person chose.</summary>
        void Delete(int movieId, MovieVersion chosenVersion);
        void RemoveVanishedFile(int movieId, string relativePath);

        /// <summary>
        /// Keep every file of every movie. A person does this after the complete data
        /// folder was restored, because the restored marks can be out of date. Return
        /// the number of files that were replaceable.
        /// </summary>
        int KeepAll();
    }

    public class MovieVersionEditor : IMovieVersionEditor
    {
        private static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(5);

        private readonly IMovieRepository _movieRepository;
        private readonly IMovieVersionReader _versionReader;
        private readonly IMultifileFileRepository _multifileFileRepository;
        private readonly IMultifileStateRepository _stateRepository;
        private readonly IMovieReconciler _reconciler;
        private readonly IMovieVersionDeletions _deletions;
        private readonly IVersionFiles _versionFiles;
        private readonly IOwnerLocks _ownerLocks;
        private readonly ICopyRepository _copyRepository;
        private readonly Logger _logger;

        public MovieVersionEditor(IMovieRepository movieRepository,
                                  IMovieVersionReader versionReader,
                                  IMultifileFileRepository multifileFileRepository,
                                  IMultifileStateRepository stateRepository,
                                  IMovieReconciler reconciler,
                                  IMovieVersionDeletions deletions,
                                  IVersionFiles versionFiles,
                                  IOwnerLocks ownerLocks,
                                  ICopyRepository copyRepository,
                                  Logger logger)
        {
            _movieRepository = movieRepository;
            _versionReader = versionReader;
            _multifileFileRepository = multifileFileRepository;
            _stateRepository = stateRepository;
            _reconciler = reconciler;
            _deletions = deletions;
            _versionFiles = versionFiles;
            _ownerLocks = ownerLocks;
            _copyRepository = copyRepository;
            _logger = logger;
        }

        public void SetKeep(int movieId, string relativePath, bool keep, long? expectedSize = null)
        {
            using var ownerLock = Lock(movieId);
            var (movie, version) = Find(movieId, relativePath);

            if (keep)
            {
                RemoveMarks(movieId, version.RelativePath);
                return;
            }

            if (expectedSize != null && version.Size != expectedSize)
            {
                throw new MultifileConflictException($"'{version.RelativePath}' is not the same file any more. Reload the page");
            }

            if (!version.IsReplaceable)
            {
                RefuseReplaceable(movie, version, version.CopyId);
                Save(version, true, version.StoredFile?.CopyId);
            }
        }

        public void SetCopy(int movieId, string relativePath, int? copyId)
        {
            using var ownerLock = Lock(movieId);
            var copies = _copyRepository.GetList();

            if (copyId != null && copies.Find(copyId) == null)
            {
                throw new MultifileConflictException("This copy does not exist any more. Reload the page");
            }

            var (movie, version) = Find(movieId, relativePath);
            var newCopyId = copies.GetCopyId(copyId, version.OfficialFile?.MediaInfo ?? version.StoredFile?.MediaInfo);

            // A file that is missing at the moment is not replaceable, but its row can
            // have the mark. Then we refuse the change until the file is back.
            var isMarked = version.StoredFile is { Replaceable: true };

            if (isMarked)
            {
                RefuseReplaceable(movie, version, newCopyId);
            }

            Save(version, isMarked, copyId);
        }

        public void Delete(int movieId, MovieVersion chosenVersion)
        {
            using var ownerLock = Lock(movieId);
            var (movie, version) = Find(movieId, chosenVersion.RelativePath);

            if (version.IsMain)
            {
                throw new MultifileConflictException("This is the main file of the movie. Delete it with the official action for movie files");
            }

            if (version.StoredFile.Id != chosenVersion.StoredFile?.Id || version.Size != chosenVersion.Size)
            {
                throw new MultifileConflictException($"'{version.RelativePath}' is not the same file any more. Reload the page");
            }

            _deletions.DeleteExtraVersion(movie, version);
        }

        public void RemoveVanishedFile(int movieId, string relativePath)
        {
            using var ownerLock = Lock(movieId);

            foreach (var (id, _) in _stateRepository.GetVanishedFiles(movieId).Where(f => RelativePaths.AreSame(f.Value.RelativePath, relativePath)))
            {
                _stateRepository.DeleteVanishedFile(movieId, id);
            }
        }

        public int KeepAll()
        {
            using var allOwnersLock = _ownerLocks.TryEnterAll(LockTimeout) ?? throw new MultifileConflictException("An import or scan is running. Try again when it has finished");
            var markedFiles = _multifileFileRepository.All().Where(f => f.Replaceable).ToArray();

            _multifileFileRepository.RemoveMarks(markedFiles);
            _logger.Info("Every file in the library is kept now. Changed {0} files", markedFiles.Length);

            return markedFiles.Length;
        }

        private IDisposable Lock(int movieId)
        {
            var ownerLock = _ownerLocks.TryEnter(movieId, LockTimeout);

            if (ownerLock != null)
            {
                return ownerLock;
            }

            throw new MultifileConflictException(_ownerLocks.IsWaitingForAll
                ? "The list of copies is being changed. Try again"
                : "An import or scan of this movie is running. Try again when it has finished");
        }

        private (Movie Movie, MovieVersion Version) Find(int movieId, string relativePath)
        {
            try
            {
                _reconciler.Reconcile(movieId);
            }
            catch (OwnerNotReadyException e)
            {
                throw new MultifileConflictException(e.Message);
            }

            var movie = _movieRepository.Get(movieId);
            var version = _versionReader.GetVersions(movie).FirstOrDefault(v => RelativePaths.AreSame(v.RelativePath, relativePath));

            if (version == null)
            {
                throw new MultifileConflictException($"'{relativePath}' is not in the library any more. Reload the page");
            }

            return (movie, version);
        }

        /// <summary>Keep the file, also when it is missing at the moment and comes back later.</summary>
        private void RemoveMarks(int movieId, string relativePath)
        {
            _multifileFileRepository.RemoveMarks(_multifileFileRepository.GetByOwner(movieId).Where(f => RelativePaths.AreSame(f.RelativePath, relativePath)).ToArray());
        }

        private void RefuseReplaceable(Movie movie, MovieVersion version, int? copyId)
        {
            if (copyId == null)
            {
                throw new MultifileConflictException("The picture size of this file is unknown, so it must be kept. Set its copy first");
            }

            // Another marked file counts also when it is missing at the moment, because it
            // can come back. A main file is measured again by scans, so we also compare
            // the size that the version has now.
            var copies = _copyRepository.GetList();

            var otherRows = _multifileFileRepository.GetByOwner(movie.Id).Where(f => f.Replaceable && !RelativePaths.AreSame(f.RelativePath, version.RelativePath));
            var otherVersions = _versionReader.GetVersions(movie).Where(v => v.IsMarked && !RelativePaths.AreSame(v.RelativePath, version.RelativePath));

            if (otherRows.Any(f => copies.GetCopyId(f.CopyId, f.MediaInfo) == copyId) || otherVersions.Any(v => v.CopyId == copyId))
            {
                throw new MultifileConflictException("There is already a replaceable file in this copy. Keep that file first");
            }

            if (!_versionFiles.HasSize(Path.Combine(movie.Path, version.RelativePath), version.Size))
            {
                throw new MultifileConflictException("The file is missing or changed on disk. Scan the movie first");
            }
        }

        private void Save(MovieVersion version, bool replaceable, int? copyId)
        {
            var storedFile = version.StoredFile ?? MovieFileMapper.ToStoredFile(version.OfficialFile, false);

            if (version.IsMain && !replaceable && copyId == null)
            {
                _multifileFileRepository.DeleteByPath(storedFile.OwnerId, storedFile.RelativePath);
                return;
            }

            storedFile.Replaceable = replaceable;
            storedFile.CopyId = copyId;
            _multifileFileRepository.Upsert(storedFile);
        }
    }
}
