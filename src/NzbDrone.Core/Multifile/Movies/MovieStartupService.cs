using System;
using System.Collections.Generic;
using System.Linq;
using NLog;
using NzbDrone.Core.Lifecycle;
using NzbDrone.Core.MediaFiles;
using NzbDrone.Core.Messaging.Events;
using NzbDrone.Core.Movies;
using NzbDrone.Core.Multifile.Files;
using NzbDrone.Core.Multifile.Storage;

namespace NzbDrone.Core.Multifile.Movies
{
    /// <summary>
    /// Finish interrupted imports and moves of folders, and repair the roles of the
    /// files at startup. This event comes before the scheduler and the queued commands
    /// start.
    /// </summary>
    public class MovieStartupService : IHandle<ApplicationStartingEvent>
    {
        private readonly IMovieRepository _movieRepository;
        private readonly IMediaFileRepository _mediaFileRepository;
        private readonly IMultifileFileRepository _multifileFileRepository;
        private readonly IReplacementOperations _operations;
        private readonly IMovieReconciler _reconciler;
        private readonly IRecycleBinPaths _recycleBinPaths;
        private readonly IMovieFolderMoves _folderMoves;
        private readonly IOwnerLocks _ownerLocks;
        private readonly Logger _logger;

        public MovieStartupService(IMovieRepository movieRepository,
                                   IMediaFileRepository mediaFileRepository,
                                   IMultifileFileRepository multifileFileRepository,
                                   IReplacementOperations operations,
                                   IMovieReconciler reconciler,
                                   IRecycleBinPaths recycleBinPaths,
                                   IMovieFolderMoves folderMoves,
                                   IOwnerLocks ownerLocks,
                                   Logger logger)
        {
            _movieRepository = movieRepository;
            _mediaFileRepository = mediaFileRepository;
            _multifileFileRepository = multifileFileRepository;
            _operations = operations;
            _reconciler = reconciler;
            _recycleBinPaths = recycleBinPaths;
            _folderMoves = folderMoves;
            _ownerLocks = ownerLocks;
            _logger = logger;
        }

        public void Handle(ApplicationStartingEvent message)
        {
            FindRecycleBin();
            var openMoveIds = RecoverFolderMoves();

            var movies = _movieRepository.All().ToList();
            var linkedFileIds = movies.Select(m => m.MovieFileId).ToHashSet();
            var officialFiles = _mediaFileRepository.All().ToList();
            var officialFileIds = officialFiles.Select(f => f.Id).ToHashSet();

            var moviesWithUnlinkedFile = officialFiles.Where(f => !linkedFileIds.Contains(f.Id)).Select(f => f.MovieId).ToHashSet();
            var moviesWithStoredFile = _multifileFileRepository.All().Select(f => f.OwnerId).ToHashSet();

            foreach (var movie in movies)
            {
                var lacksMainFile = moviesWithStoredFile.Contains(movie.Id) && !officialFileIds.Contains(movie.MovieFileId);

                if (lacksMainFile || moviesWithUnlinkedFile.Contains(movie.Id) || openMoveIds.Contains(movie.Id) || HasUnfinishedImport(movie))
                {
                    Reconcile(movie);
                }
            }
        }

        /// <summary>Write the id file into a recycle bin that was set before the first start of this build.</summary>
        private void FindRecycleBin()
        {
            try
            {
                if (_recycleBinPaths.IsUnavailable)
                {
                    _logger.Warn("The recycle bin is not available, so no file can be replaced. Check that its disk is mounted");
                }
            }
            catch (Exception e)
            {
                _logger.Error(e, "Unable to check the recycle bin");
            }
        }

        private List<int> RecoverFolderMoves()
        {
            try
            {
                return _folderMoves.RecoverAll();
            }
            catch (Exception e)
            {
                _logger.Error(e, "Unable to finish the moves of folders that were running when the app ended. We try again before the next scan or import");
                return new List<int>();
            }
        }

        private bool HasUnfinishedImport(Movie movie)
        {
            try
            {
                return _operations.HasUnfinished(movie.Path);
            }
            catch (Exception e)
            {
                _logger.Error(e, "Unable to look for unfinished imports in '{0}'", movie.Path);
                return false;
            }
        }

        private void Reconcile(Movie movie)
        {
            try
            {
                using (_ownerLocks.Enter(movie.Id))
                {
                    _reconciler.Reconcile(movie.Id);
                }
            }
            catch (Exception e)
            {
                _logger.Error(e, "Unable to repair the files of '{0}'. We try again before the next import", movie);
            }
        }
    }
}
