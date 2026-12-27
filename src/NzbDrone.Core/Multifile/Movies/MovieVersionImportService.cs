using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NLog;
using NzbDrone.Common.Disk;
using NzbDrone.Common.Extensions;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.MediaFiles;
using NzbDrone.Core.MediaFiles.MovieImport;
using NzbDrone.Core.Movies;
using NzbDrone.Core.Multifile.Decisions;
using NzbDrone.Core.Multifile.Files;
using NzbDrone.Core.Multifile.Storage;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.RootFolders;

namespace NzbDrone.Core.Multifile.Movies
{
    /// <summary>
    /// Brings a new file into the folder of a movie. We only replace files that the
    /// policy selects, and we move them to the recycle bin first.
    /// </summary>
    public class MovieVersionImportService : IUpgradeMediaFiles
    {
        private readonly IMovieRepository _movieRepository;
        private readonly IMovieVersionDecisions _decisions;
        private readonly IMovieVersionReader _versionReader;
        private readonly IMovieReconciler _reconciler;
        private readonly IMovieExtraFiles _extraFiles;
        private readonly IMoveMovieFiles _movieFileMover;
        private readonly IReplacementOperations _operations;
        private readonly IRecycleBinPaths _recycleBinPaths;
        private readonly IVersionFiles _versionFiles;
        private readonly IFileIdentities _identities;
        private readonly IOwnerLocks _ownerLocks;
        private readonly IDatabaseIdentity _databaseIdentity;
        private readonly IMultifileStateRepository _stateRepository;
        private readonly IRootFolderService _rootFolderService;
        private readonly IDiskProvider _diskProvider;
        private readonly IConfigService _configService;
        private readonly Logger _logger;

        public MovieVersionImportService(IMovieRepository movieRepository,
                                         IMovieVersionDecisions decisions,
                                         IMovieVersionReader versionReader,
                                         IMovieReconciler reconciler,
                                         IMovieExtraFiles extraFiles,
                                         IMoveMovieFiles movieFileMover,
                                         IReplacementOperations operations,
                                         IRecycleBinPaths recycleBinPaths,
                                         IVersionFiles versionFiles,
                                         IFileIdentities identities,
                                         IOwnerLocks ownerLocks,
                                         IDatabaseIdentity databaseIdentity,
                                         IMultifileStateRepository stateRepository,
                                         IRootFolderService rootFolderService,
                                         IDiskProvider diskProvider,
                                         IConfigService configService,
                                         Logger logger)
        {
            _movieRepository = movieRepository;
            _decisions = decisions;
            _versionReader = versionReader;
            _reconciler = reconciler;
            _extraFiles = extraFiles;
            _movieFileMover = movieFileMover;
            _operations = operations;
            _recycleBinPaths = recycleBinPaths;
            _versionFiles = versionFiles;
            _identities = identities;
            _ownerLocks = ownerLocks;
            _databaseIdentity = databaseIdentity;
            _stateRepository = stateRepository;
            _rootFolderService = rootFolderService;
            _diskProvider = diskProvider;
            _configService = configService;
            _logger = logger;
        }

        public MovieFileMoveResult UpgradeMovieFile(MovieFile movieFile, LocalMovie localMovie, bool copyOnly = false)
        {
            if (_configService.UseScriptImport)
            {
                throw new ImportRefusedException("Import scripts are not supported by this build, because a script can overwrite existing files");
            }

            var movie = localMovie.Movie;
            var rootFolder = _diskProvider.GetParentFolder(movie.Path);

            if (!_diskProvider.FolderExists(rootFolder))
            {
                throw new RootFolderNotFoundException($"Root folder '{rootFolder}' was not found.");
            }

            string destination;
            ReplacementRecord record;

            using (_ownerLocks.Enter(movie.Id))
            {
                _reconciler.Reconcile(movie.Id);

                // This creates the folder of the movie, so we first had to check that its
                // disk is mounted and that no move of the folder is open.
                destination = _movieFileMover.PrepareDestination(movieFile, localMovie);
                record = CreateRecord(movieFile, localMovie, copyOnly);
                Plan(record, movieFile, localMovie, destination);
            }

            // Copying a large file can take minutes, so other work on the movie can go
            // on in the meantime. We plan again afterwards.
            _operations.Prepare(movie.Path, record, !copyOnly || _configService.CopyUsingHardlinks);

            var ownerLock = _ownerLocks.Enter(movie.Id);

            try
            {
                return Replace(record, movieFile, localMovie, destination, ownerLock);
            }
            catch
            {
                _operations.Release(record);
                ownerLock.Dispose();
                throw;
            }
        }

        private MovieFileMoveResult Replace(ReplacementRecord record, MovieFile movieFile, LocalMovie localMovie, string destination, IDisposable ownerLock)
        {
            var movie = localMovie.Movie;

            try
            {
                _reconciler.Reconcile(movie.Id);
                Plan(record, movieFile, localMovie, destination);
            }
            catch
            {
                _operations.Undo(movie.Path, record);
                throw;
            }

            var oldPaths = record.OldFiles.Select(f => f.RelativePath).ToList();
            var oldFiles = GetOldFiles(movie, record);
            var extraPaths = oldPaths.Any() ? _extraFiles.FindFor(movie, oldPaths) : new List<string>();

            _operations.Replace(movie.Path, record);

            movieFile.RelativePath = record.NewFile.RelativePath;
            localMovie.FileNameBeforeRename = movieFile.RelativePath;
            localMovie.OldFiles = oldFiles;
            localMovie.ManualImportBatch?.ImportedPaths.Add(Path.Combine(movie.Path, movieFile.RelativePath));

            _movieFileMover.ApplyAttributes(movieFile, movie);
            _extraFiles.Recycle(movie, extraPaths);
            _reconciler.StoreReplacement(record);
            AllowAutomaticAfterPick(localMovie);

            return new MovieFileMoveResult
            {
                MovieFile = movieFile,
                OldFiles = oldFiles,
                VersionImport = new MovieVersionImport(record.Outcome, () => _operations.Close(movie.Path, record), completed => Finish(record, completed, ownerLock))
            };
        }

        private ReplacementRecord CreateRecord(MovieFile movieFile, LocalMovie localMovie, bool copyOnly)
        {
            return new ReplacementRecord
            {
                Id = Guid.NewGuid().ToString("N"),
                OwnerId = localMovie.Movie.Id,
                Started = DateTime.UtcNow,
                SourcePath = localMovie.Path,
                SourceModified = _versionFiles.GetDate(localMovie.Path),
                DeleteSource = !copyOnly && CanDeleteSource(localMovie),
                DownloadId = localMovie.DownloadItem?.DownloadId,
                NewFile = MovieFileMapper.ToStoredFile(movieFile, false)
            };
        }

        /// <summary>
        /// Decide what to replace, choose the final name and the paths in the recycle
        /// bin, and write them to the record. Throw when the file is refused.
        /// </summary>
        private void Plan(ReplacementRecord record, MovieFile movieFile, LocalMovie localMovie, string destination)
        {
            var movie = localMovie.Movie;

            if (_movieRepository.Get(movie.Id).Path != movie.Path)
            {
                throw new ImportRefusedException("The folder of the movie changed during the import");
            }

            var decision = _decisions.DecideImport(localMovie);

            if (decision.IsRefused)
            {
                throw new ImportRefusedException(decision.Message);
            }

            var replaced = decision.Replaces.Cast<MovieVersion>().ToList();

            record.DatabaseId = _databaseIdentity.CurrentId;
            record.Outcome = decision.Outcome;
            record.OldFiles.Clear();
            record.RecycleBin = replaced.Any() ? _recycleBinPaths.Find() : null;

            if (replaced.Any() && record.RecycleBin == null)
            {
                throw new ImportRefusedException("The recycle bin is not available any more");
            }

            foreach (var version in replaced)
            {
                record.OldFiles.Add(new ReplacedFile
                {
                    RelativePath = version.RelativePath,
                    Size = version.Size,
                    OfficialFileId = version.OfficialFile?.Id,
                    RecycleBinPath = _recycleBinPaths.GetFreePath(record.RecycleBin, movie.Path, version.RelativePath, record.OldFiles.Select(f => f.RecycleBinPath).ToList())
                });
            }

            // A person who moves a file of the library to another movie does not end Keep.
            var isMovedInLibrary = record.DeleteSource && IsInLibrary(localMovie);

            record.NewFile = MovieFileMapper.ToStoredFile(movieFile, decision.Replaceable && !isMovedInLibrary);
            record.NewFile.MediaInfo = localMovie.MediaInfo;
            record.NewFile.RelativePath = GetFinalPath(localMovie, destination, replaced);
        }

        private string GetFinalPath(LocalMovie localMovie, string destination, List<MovieVersion> replaced)
        {
            var movie = localMovie.Movie;
            var relativePath = movie.Path.GetRelativePath(destination);

            var usedNames = _versionReader.GetNamedVideos(movie)
                .Where(path => !replaced.Any(r => RelativePaths.AreSame(r.RelativePath, path)))
                .Select(RelativePaths.WithoutExtension)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var freePath = FreeName.ForPath(relativePath, path =>
                !usedNames.Contains(RelativePaths.WithoutExtension(path)) &&
                (replaced.Any(r => RelativePaths.AreSame(r.RelativePath, path)) || !_versionFiles.EntryExists(Path.Combine(movie.Path, path))));

            if (freePath != relativePath && _decisions.GetSource(localMovie) == VersionSource.Automatic)
            {
                throw new ImportRefusedException($"The name '{relativePath}' is already used by another file");
            }

            return freePath;
        }

        /// <summary>
        /// An automatic import never deletes a source inside a library folder. It can
        /// be a file of another movie.
        /// </summary>
        private bool CanDeleteSource(LocalMovie localMovie)
        {
            return localMovie.ManualImportBatch != null || !IsInLibrary(localMovie);
        }

        /// <summary>
        /// Return whether the source is in a library folder or in the folder of a movie. We
        /// compare the movie folders too, because a link can lead directly to one of them.
        /// </summary>
        private bool IsInLibrary(LocalMovie localMovie)
        {
            return _rootFolderService.All().Select(r => r.Path)
                .Concat(_movieRepository.AllMoviePaths().Values)
                .Where(_versionFiles.FolderExists)
                .Any(folder => _identities.IsInside(folder, localMovie.Path) != false);
        }

        private List<DeletedMovieFile> GetOldFiles(Movie movie, ReplacementRecord record)
        {
            var versions = _versionReader.GetVersions(movie);

            return record.OldFiles.Select(oldFile =>
            {
                var version = versions.First(v => RelativePaths.AreSame(v.RelativePath, oldFile.RelativePath));
                var movieFile = version.OfficialFile ?? MovieFileMapper.ToMovieFile(version.StoredFile, movie);

                movieFile.Movie = movie;

                return new DeletedMovieFile(movieFile, oldFile.RecycleBinPath);
            }).ToList();
        }

        private void AllowAutomaticAfterPick(LocalMovie localMovie)
        {
            if (_decisions.GetSource(localMovie) == VersionSource.Automatic)
            {
                return;
            }

            foreach (var (id, vanishedFile) in _stateRepository.GetVanishedFiles(localMovie.Movie.Id))
            {
                vanishedFile.BlocksAutomatic = false;
                _stateRepository.UpdateVanishedFile(id, vanishedFile);
            }
        }

        private void Finish(ReplacementRecord record, bool isCompleted, IDisposable ownerLock)
        {
            try
            {
                if (!isCompleted)
                {
                    _operations.Release(record);
                    _reconciler.Reconcile(record.OwnerId);
                }
            }
            catch (Exception e)
            {
                _logger.Error(e, "Unable to finish the import of '{0}'. We try again before the next import", record.NewFile.RelativePath);
            }
            finally
            {
                ownerLock.Dispose();
            }
        }
    }
}
