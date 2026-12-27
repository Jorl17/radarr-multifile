using System;
using System.Linq;
using NLog;
using NzbDrone.Common.Instrumentation.Extensions;
using NzbDrone.Core.Lifecycle;
using NzbDrone.Core.MediaFiles;
using NzbDrone.Core.Messaging;
using NzbDrone.Core.Messaging.Commands;
using NzbDrone.Core.Messaging.Events;
using NzbDrone.Core.Movies;
using NzbDrone.Core.Multifile.Storage;

namespace NzbDrone.Core.Multifile.Movies
{
    /// <summary>
    /// Scan every movie once after a database is adopted or restored, so second
    /// copies in the folders get a row and are kept.
    /// </summary>
    public class MovieFirstScanService : IHandle<ApplicationStartedEvent>, IExecute<FirstScanCommand>
    {
        private readonly IFirstScan _firstScan;
        private readonly IMovieService _movieService;
        private readonly IDiskScanService _diskScanService;
        private readonly IManageCommandQueue _commandQueueManager;
        private readonly Logger _logger;

        public MovieFirstScanService(IFirstScan firstScan,
                                     IMovieService movieService,
                                     IDiskScanService diskScanService,
                                     IManageCommandQueue commandQueueManager,
                                     Logger logger)
        {
            _firstScan = firstScan;
            _movieService = movieService;
            _diskScanService = diskScanService;
            _commandQueueManager = commandQueueManager;
            _logger = logger;
        }

        /// <summary>
        /// Queue the scan after CommandQueueManager has read the stored commands in
        /// the same event. In the other order, the new command is read and queued again.
        /// </summary>
        [EventHandleOrder(EventHandleOrder.Last)]
        public void Handle(ApplicationStartedEvent message)
        {
            if (_firstScan.GetState() != null)
            {
                _commandQueueManager.Push(new FirstScanCommand());
            }
        }

        public void Execute(FirstScanCommand message)
        {
            var state = _firstScan.GetState();

            if (state == null)
            {
                return;
            }

            var movies = _movieService.GetAllMovies()
                .Where(m => m.Id > state.LastOwnerId || state.SkippedOwnerIds.Contains(m.Id))
                .OrderBy(m => m.Id)
                .ToList();

            for (var i = 0; i < movies.Count; i++)
            {
                _logger.ProgressInfo("Scanning the existing library: {0} of {1}", i + 1, movies.Count);
                Scan(movies[i]);
            }

            _firstScan.Finish();
        }

        private void Scan(Movie movie)
        {
            _firstScan.Start(movie.Id);

            try
            {
                _diskScanService.Scan(movie);
            }
            catch (Exception e)
            {
                _logger.Error(e, "Unable to scan '{0}'", movie);
            }
        }
    }
}
