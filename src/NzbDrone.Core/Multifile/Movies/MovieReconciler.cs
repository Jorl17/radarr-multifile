using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NLog;
using NzbDrone.Core.History;
using NzbDrone.Core.Languages;
using NzbDrone.Core.MediaFiles;
using NzbDrone.Core.MediaFiles.Events;
using NzbDrone.Core.Messaging.Events;
using NzbDrone.Core.Movies;
using NzbDrone.Core.Multifile.Decisions;
using NzbDrone.Core.Multifile.Files;
using NzbDrone.Core.Multifile.Storage;
using NzbDrone.Core.Qualities;

namespace NzbDrone.Core.Multifile.Movies
{
    public interface IMovieReconciler
    {
        /// <summary>
        /// Finish or undo interrupted imports, move official rows without a movie to
        /// our table, and make an extra version the main file when there is none.
        /// Throw OwnerNotReadyException when an import is still open or the disk of the
        /// movie is not mounted. Call this with the lock of the movie.
        /// </summary>
        void Reconcile(int movieId);

        /// <summary>Return the movies for which the last call of Reconcile failed, because an import is open or a disk is missing.</summary>
        List<int> GetBlockedMovieIds();

        /// <summary>
        /// Update the rows after the files of a replacement were moved: store the new
        /// file and remove the rows of the old files.
        /// </summary>
        void StoreReplacement(ReplacementRecord record);
    }

    public class MovieReconciler : IMovieReconciler
    {
        private readonly IMovieRepository _movieRepository;
        private readonly IMediaFileRepository _mediaFileRepository;
        private readonly IMediaFileService _mediaFileService;
        private readonly IMainMovieFileRepository _mainMovieFileRepository;
        private readonly IMultifileFileRepository _multifileFileRepository;
        private readonly IMultifileStateRepository _stateRepository;
        private readonly IMovieLibraryFolders _libraryFolders;
        private readonly IMovieVersionReader _versionReader;
        private readonly IReplacementOperations _operations;
        private readonly IMovieFolderMoves _folderMoves;
        private readonly IHistoryRepository _historyRepository;
        private readonly IVersionFiles _versionFiles;
        private readonly IEventAggregator _eventAggregator;
        private readonly Logger _logger;
        private readonly ConcurrentDictionary<int, bool> _blockedMovieIds = new();

        public MovieReconciler(IMovieRepository movieRepository,
                               IMediaFileRepository mediaFileRepository,
                               IMediaFileService mediaFileService,
                               IMainMovieFileRepository mainMovieFileRepository,
                               IMultifileFileRepository multifileFileRepository,
                               IMultifileStateRepository stateRepository,
                               IMovieLibraryFolders libraryFolders,
                               IMovieVersionReader versionReader,
                               IReplacementOperations operations,
                               IMovieFolderMoves folderMoves,
                               IHistoryRepository historyRepository,
                               IVersionFiles versionFiles,
                               IEventAggregator eventAggregator,
                               Logger logger)
        {
            _movieRepository = movieRepository;
            _mediaFileRepository = mediaFileRepository;
            _mediaFileService = mediaFileService;
            _mainMovieFileRepository = mainMovieFileRepository;
            _multifileFileRepository = multifileFileRepository;
            _stateRepository = stateRepository;
            _libraryFolders = libraryFolders;
            _versionReader = versionReader;
            _operations = operations;
            _folderMoves = folderMoves;
            _historyRepository = historyRepository;
            _versionFiles = versionFiles;
            _eventAggregator = eventAggregator;
            _logger = logger;
        }

        public void Reconcile(int movieId)
        {
            var movie = _movieRepository.Get(movieId);

            // Until the end of this method, the movie counts as blocked.
            _blockedMovieIds[movieId] = true;
            FinishFolderMove(movie);
            _libraryFolders.EnsureAvailable(movie);

            if (!_operations.Recover(movie.Path, movieId, StoreRecovered, message => KeepEverything(movieId, message)))
            {
                throw new OwnerNotReadyException($"An earlier import of '{movie}' is not finished. Check that the disk of the movie and the recycle bin are available");
            }

            MoveUnlinkedFiles(_movieRepository.Get(movieId));
            Promote(_movieRepository.Get(movieId));
            _blockedMovieIds.TryRemove(movieId, out _);
        }

        public List<int> GetBlockedMovieIds()
        {
            return _blockedMovieIds.Keys.ToList();
        }

        public void StoreReplacement(ReplacementRecord record)
        {
            if (record.Outcome == ReplacementOutcome.Extra || record.NewFile.Replaceable)
            {
                _multifileFileRepository.Save(record.NewFile);
            }
            else
            {
                _multifileFileRepository.DeleteByPath(record.OwnerId, record.NewFile.RelativePath);
            }

            foreach (var oldFile in record.OldFiles)
            {
                if (!RelativePaths.AreSame(oldFile.RelativePath, record.NewFile.RelativePath))
                {
                    _multifileFileRepository.DeleteByPath(record.OwnerId, oldFile.RelativePath);
                }

                var officialFile = oldFile.OfficialFileId.HasValue ? _mediaFileRepository.Find(oldFile.OfficialFileId.Value) : null;

                // After a restore, the id can belong to a file of another movie.
                if (officialFile != null && officialFile.MovieId == record.OwnerId && officialFile.Size == oldFile.Size && RelativePaths.AreSame(officialFile.RelativePath, oldFile.RelativePath))
                {
                    _mediaFileService.Delete(officialFile, DeleteMediaFileReason.Upgrade);
                }
            }
        }

        /// <summary>Throw when the path of the movie changes, because the caller still has the old one.</summary>
        private void FinishFolderMove(Movie movie)
        {
            if (!_folderMoves.Recover(movie.Id))
            {
                throw new OwnerNotReadyException($"An earlier move of the folder of '{movie}' is not finished, and we cannot find its files. Check that both disks are mounted, or save the correct path");
            }

            var path = _movieRepository.Get(movie.Id).Path;

            if (path != movie.Path)
            {
                throw new OwnerNotReadyException($"We found the folder of '{movie}' at '{path}' after an interrupted move. Scan the movie again");
            }
        }

        private void StoreRecovered(ReplacementRecord record)
        {
            // After the last step of an import, the official row can already be there.
            if (!HasOfficialRow(record))
            {
                StoreReplacement(record);

                if (record.Outcome == ReplacementOutcome.Main && !HasMainFile(_movieRepository.Get(record.OwnerId)))
                {
                    MakeMain(_movieRepository.Get(record.OwnerId), record.NewFile);
                }
                else
                {
                    _multifileFileRepository.Save(record.NewFile);
                }
            }

            AddMissingHistory(record);
        }

        private void KeepEverything(int movieId, string message)
        {
            _logger.Warn(message);
            _multifileFileRepository.RemoveMarks(_multifileFileRepository.GetByOwner(movieId).ToArray());
            _stateRepository.AddWarning(movieId, message);
        }

        private bool HasOfficialRow(ReplacementRecord record)
        {
            return _mediaFileRepository.GetFilesByMovie(record.OwnerId)
                .Any(f => RelativePaths.AreSame(f.RelativePath, record.NewFile.RelativePath) &&
                          f.Size == record.NewFile.Size &&
                          !record.OldFiles.Any(o => o.OfficialFileId == f.Id));
        }

        private void AddMissingHistory(ReplacementRecord record)
        {
            var movie = _movieRepository.Get(record.OwnerId);
            var isInHistory = _historyRepository.GetByMovieId(movie.Id, MovieHistoryEventType.DownloadFolderImported)
                .Any(h => h.Date >= record.Started && h.Data.GetValueOrDefault("droppedPath") == record.SourcePath);

            if (isInHistory)
            {
                return;
            }

            var history = new MovieHistory
            {
                EventType = MovieHistoryEventType.DownloadFolderImported,
                Date = DateTime.UtcNow,
                MovieId = movie.Id,
                Quality = record.NewFile.Quality,
                Languages = record.NewFile.Languages ?? new List<Language>(),
                SourceTitle = record.NewFile.SceneName ?? Path.GetFileNameWithoutExtension(record.SourcePath),
                DownloadId = record.DownloadId
            };

            history.Data.Add("DroppedPath", record.SourcePath);
            history.Data.Add("ImportedPath", Path.Combine(movie.Path, record.NewFile.RelativePath));
            history.Data.Add("ReleaseGroup", record.NewFile.ReleaseGroup);
            history.Data.Add("Size", record.NewFile.Size.ToString());

            _historyRepository.Insert(history);
        }

        private void MoveUnlinkedFiles(Movie movie)
        {
            var officialFiles = _mediaFileRepository.GetFilesByMovie(movie.Id);
            var mainFile = officialFiles.FirstOrDefault(f => f.Id == movie.MovieFileId);

            foreach (var officialFile in officialFiles.Where(f => f != mainFile))
            {
                var isStored = _multifileFileRepository.GetByOwner(movie.Id)
                    .Any(f => RelativePaths.AreSame(f.RelativePath, officialFile.RelativePath) && f.Size == officialFile.Size);

                var isMainFile = mainFile != null && RelativePaths.AreSame(mainFile.RelativePath, officialFile.RelativePath);

                if (!isStored && !isMainFile)
                {
                    _logger.Info("Keeping '{0}' as an extra version, because it is not the main file of the movie", officialFile.RelativePath);
                    _multifileFileRepository.Save(MovieFileMapper.ToStoredFile(officialFile, false));
                }

                _mediaFileRepository.Delete(officialFile.Id);
            }
        }

        private void Promote(Movie movie)
        {
            if (HasMainFile(movie))
            {
                return;
            }

            var comparer = new QualityModelComparer(movie.QualityProfile);

            var best = _versionReader.GetVersions(movie)
                .Where(v => _versionFiles.HasSize(Path.Combine(movie.Path, v.RelativePath), v.Size))
                .OrderByDescending(v => v.StoredFile.Quality, comparer)
                .ThenByDescending(v => v.Size)
                .FirstOrDefault();

            if (best != null)
            {
                _logger.Info("Making '{0}' the main file, because the movie has no main file", best.RelativePath);
                MakeMain(movie, best.StoredFile);
            }
        }

        private void MakeMain(Movie movie, MultifileFile storedFile)
        {
            var movieFile = _mainMovieFileRepository.InsertAndLink(MovieFileMapper.ToMovieFile(storedFile, movie));

            if (!storedFile.Replaceable && storedFile.CopyId == null)
            {
                _multifileFileRepository.DeleteByPath(movie.Id, storedFile.RelativePath);
            }

            _eventAggregator.PublishEvent(new MovieFileAddedEvent(movieFile));
        }

        private bool HasMainFile(Movie movie)
        {
            return movie.MovieFileId > 0 && _mediaFileRepository.Find(movie.MovieFileId) != null;
        }
    }
}
