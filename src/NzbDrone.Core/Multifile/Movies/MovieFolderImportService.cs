using System.Linq;
using NzbDrone.Common.Extensions;
using NzbDrone.Core.MediaFiles;
using NzbDrone.Core.MediaFiles.MediaInfo;
using NzbDrone.Core.Movies;
using NzbDrone.Core.Multifile.Decisions;
using NzbDrone.Core.Multifile.Files;
using NzbDrone.Core.Multifile.Storage;
using NzbDrone.Core.Parser.Model;

namespace NzbDrone.Core.Multifile.Movies
{
    public interface IMovieFolderImport
    {
        /// <summary>
        /// Return whether the file is in the folder of the movie. When the file has
        /// another path that leads there, change its path to the one in the folder.
        /// </summary>
        bool IsInMovieFolder(LocalMovie localMovie);

        /// <summary>
        /// Add a file that is already in the folder of the movie, or update its rows
        /// when it has some. We never move or replace a file here. A new file is
        /// always kept.
        /// </summary>
        MovieVersionImport Import(MovieFile movieFile, LocalMovie localMovie);
    }

    public class MovieFolderImportService : IMovieFolderImport
    {
        private readonly IMovieRepository _movieRepository;
        private readonly IMediaFileRepository _mediaFileRepository;
        private readonly IMultifileFileRepository _multifileFileRepository;
        private readonly IMultifileStateRepository _stateRepository;
        private readonly IMovieVersionDecisions _decisions;
        private readonly IMovieReconciler _reconciler;
        private readonly IFileIdentities _identities;
        private readonly IOwnerLocks _ownerLocks;

        public MovieFolderImportService(IMovieRepository movieRepository,
                                        IMediaFileRepository mediaFileRepository,
                                        IMultifileFileRepository multifileFileRepository,
                                        IMultifileStateRepository stateRepository,
                                        IMovieVersionDecisions decisions,
                                        IMovieReconciler reconciler,
                                        IFileIdentities identities,
                                        IOwnerLocks ownerLocks)
        {
            _movieRepository = movieRepository;
            _mediaFileRepository = mediaFileRepository;
            _multifileFileRepository = multifileFileRepository;
            _stateRepository = stateRepository;
            _decisions = decisions;
            _reconciler = reconciler;
            _identities = identities;
            _ownerLocks = ownerLocks;
        }

        public bool IsInMovieFolder(LocalMovie localMovie)
        {
            localMovie.Path = _identities.GetPathBelow(localMovie.Movie.Path, localMovie.Path);

            return localMovie.Movie.Path.IsParentPath(localMovie.Path);
        }

        public MovieVersionImport Import(MovieFile movieFile, LocalMovie localMovie)
        {
            var ownerLock = _ownerLocks.Enter(movieFile.MovieId);

            try
            {
                _reconciler.Reconcile(movieFile.MovieId);

                if (_movieRepository.Get(movieFile.MovieId).Path != localMovie.Movie.Path)
                {
                    throw new ImportRefusedException("The folder of the movie changed during the import");
                }

                var outcome = Store(movieFile, localMovie);

                RemoveVanishedEntry(movieFile);

                return new MovieVersionImport(outcome, () => { }, _ => ownerLock.Dispose());
            }
            catch
            {
                ownerLock.Dispose();
                throw;
            }
        }

        private ReplacementOutcome Store(MovieFile movieFile, LocalMovie localMovie)
        {
            var isMain = _mediaFileRepository.GetFilesByMovie(movieFile.MovieId).Any(f => RelativePaths.AreSame(f.RelativePath, movieFile.RelativePath));
            var storedFile = _multifileFileRepository.GetByOwner(movieFile.MovieId).FirstOrDefault(f => RelativePaths.AreSame(f.RelativePath, movieFile.RelativePath));

            if (storedFile != null)
            {
                movieFile.MediaInfo ??= localMovie.MediaInfo ?? storedFile.MediaInfo;
                movieFile.DateAdded = storedFile.DateAdded;

                // The mark is for the file that we imported, so it does not apply to
                // another file under the same name. A file with the same size can still
                // have another picture.
                var isSameFile = storedFile.Size == movieFile.Size && HasSamePicture(storedFile.MediaInfo, movieFile.MediaInfo);
                var updatedFile = MovieFileMapper.ToStoredFile(movieFile, isSameFile && storedFile.Replaceable);

                updatedFile.CopyId = isSameFile ? storedFile.CopyId : null;
                _multifileFileRepository.Save(updatedFile);
            }

            if (isMain)
            {
                return ReplacementOutcome.Main;
            }

            if (storedFile != null)
            {
                return ReplacementOutcome.Extra;
            }

            var outcome = _decisions.DecideImport(localMovie).Outcome;

            if (outcome == ReplacementOutcome.Extra)
            {
                movieFile.MediaInfo ??= localMovie.MediaInfo;
                _multifileFileRepository.Save(MovieFileMapper.ToStoredFile(movieFile, false));
            }

            return outcome;
        }

        private static bool HasSamePicture(MediaInfoModel first, MediaInfoModel second)
        {
            return first?.Width == second?.Width && first?.Height == second?.Height;
        }

        /// <summary>
        /// Forget a vanished file that returned. We recognise it by its size, because
        /// a person can also have renamed it.
        /// </summary>
        private void RemoveVanishedEntry(MovieFile movieFile)
        {
            foreach (var (id, _) in _stateRepository.GetVanishedFiles(movieFile.MovieId).Where(v => v.Value.Size == movieFile.Size))
            {
                _stateRepository.DeleteVanishedFile(movieFile.MovieId, id);
            }
        }
    }
}
