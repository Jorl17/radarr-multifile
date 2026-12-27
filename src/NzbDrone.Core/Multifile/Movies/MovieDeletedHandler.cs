using System.Collections.Generic;
using System.Linq;
using NLog;
using NzbDrone.Core.Messaging.Events;
using NzbDrone.Core.Movies;
using NzbDrone.Core.Movies.Events;
using NzbDrone.Core.Multifile.Files;
using NzbDrone.Core.Multifile.Storage;

namespace NzbDrone.Core.Multifile.Movies
{
    /// <summary>Remove our rows of a movie that was removed from the library.</summary>
    public class MovieDeletedHandler : IHandle<MoviesDeletedEvent>
    {
        private readonly IMultifileFileRepository _multifileFileRepository;
        private readonly IMultifileStateRepository _stateRepository;
        private readonly IFirstScan _firstScan;
        private readonly IVersionFiles _versionFiles;
        private readonly IOwnerLocks _ownerLocks;
        private readonly Logger _logger;

        public MovieDeletedHandler(IMultifileFileRepository multifileFileRepository,
                                   IMultifileStateRepository stateRepository,
                                   IFirstScan firstScan,
                                   IVersionFiles versionFiles,
                                   IOwnerLocks ownerLocks,
                                   Logger logger)
        {
            _multifileFileRepository = multifileFileRepository;
            _stateRepository = stateRepository;
            _firstScan = firstScan;
            _versionFiles = versionFiles;
            _ownerLocks = ownerLocks;
            _logger = logger;
        }

        public void Handle(MoviesDeletedEvent message)
        {
            using var sharedLock = _ownerLocks.EnterShared();
            var movieIds = message.Movies.Select(m => m.Id).ToList();

            WarnAboutUnfinishedMoves(message.Movies);
            _multifileFileRepository.DeleteForOwners(movieIds);
            _stateRepository.DeleteForOwners(movieIds);
            movieIds.ForEach(_firstScan.MarkScanned);
        }

        /// <summary>
        /// We delete the record of an unfinished folder move with the movie. The log then
        /// contains the only information about where the files can be.
        /// </summary>
        private void WarnAboutUnfinishedMoves(IEnumerable<Movie> movies)
        {
            var moves = _stateRepository.GetFolderMoves().ToLookup(m => m.OwnerId, m => m.Move);

            foreach (var movie in movies)
            {
                foreach (var move in moves[movie.Id])
                {
                    _logger.Warn("'{0}' was removed while its folder was moving from '{1}' to '{2}'. Its files can be in both folders", movie.Title, move.Source, move.Destination);

                    if (_versionFiles.FolderExists(move.TemporaryPath))
                    {
                        _logger.Warn("Copies from this move can also be in '{0}'", move.TemporaryPath);
                    }
                }
            }
        }
    }
}
