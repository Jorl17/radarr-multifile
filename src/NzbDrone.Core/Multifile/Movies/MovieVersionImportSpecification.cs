using System.Collections.Generic;
using System.Linq;
using NzbDrone.Common.Extensions;
using NzbDrone.Core.Download;
using NzbDrone.Core.History;
using NzbDrone.Core.MediaFiles.MovieImport;
using NzbDrone.Core.Multifile.Decisions;
using NzbDrone.Core.Parser.Model;

namespace NzbDrone.Core.Multifile.Movies
{
    /// <summary>
    /// Compare a downloaded file with the existing versions of the movie. This check
    /// takes the place of the official upgrade check for imports.
    /// </summary>
    public class MovieVersionImportSpecification : IImportDecisionEngineSpecification
    {
        private readonly IMovieVersionDecisions _decisions;
        private readonly IHistoryRepository _historyRepository;

        public MovieVersionImportSpecification(IMovieVersionDecisions decisions, IHistoryRepository historyRepository)
        {
            _decisions = decisions;
            _historyRepository = historyRepository;
        }

        public ImportSpecDecision IsSatisfiedBy(LocalMovie localMovie, DownloadClientItem downloadClientItem)
        {
            if (IsAlreadyImported(localMovie, downloadClientItem))
            {
                return ImportSpecDecision.Reject(ImportRejectionReason.MovieAlreadyImported, "This file of the download was already imported");
            }

            var decision = _decisions.DecideImport(localMovie);

            if (!decision.IsRefused)
            {
                return ImportSpecDecision.Accept();
            }

            var reason = decision.Reason == RefusalReason.NotAnUpgrade ? ImportRejectionReason.NotQualityUpgrade : ImportRejectionReason.Unknown;

            return ImportSpecDecision.Reject(reason, decision.Message);
        }

        /// <summary>
        /// Return whether this source file was imported after the last time its
        /// release was grabbed. A person can delete or move the result, and the
        /// download must not come back.
        /// </summary>
        private bool IsAlreadyImported(LocalMovie localMovie, DownloadClientItem downloadClientItem)
        {
            if (downloadClientItem?.DownloadId.IsNullOrWhiteSpace() != false)
            {
                return false;
            }

            var history = _historyRepository.FindByDownloadId(downloadClientItem.DownloadId)
                .Where(h => h.MovieId == localMovie.Movie.Id)
                .ToList();

            var lastImport = history
                .Where(h => h.EventType == MovieHistoryEventType.DownloadFolderImported && h.Data.GetValueOrDefault("droppedPath") == localMovie.Path)
                .MaxBy(h => h.Date);

            var lastGrab = history.Where(h => h.EventType == MovieHistoryEventType.Grabbed).MaxBy(h => h.Date);

            return lastImport != null && (lastGrab == null || lastImport.Date >= lastGrab.Date);
        }
    }
}
