using System.Collections.Generic;
using System.Linq;
using NzbDrone.Core.DecisionEngine;
using NzbDrone.Core.IndexerSearch.Definitions;
using NzbDrone.Core.Multifile.Copies;
using NzbDrone.Core.Multifile.Decisions;
using NzbDrone.Core.Multifile.Movies;
using NzbDrone.Core.Parser.Model;

namespace Radarr.Api.V3.Multifile
{
    public enum ReleaseOutcome
    {
        Refuse,
        Add,
        Replace
    }

    public class ReleaseMultifileResource
    {
        public ReleaseOutcome Outcome { get; set; }

        /// <summary>Null when the quality is unknown.</summary>
        public int? CopyId { get; set; }

        /// <summary>The relative paths of the files that the release would replace.</summary>
        public List<string> Replaces { get; set; }

        /// <summary>The reason when the outcome is Refuse.</summary>
        public string Message { get; set; }
    }

    public interface IReleasePreview
    {
        /// <summary>
        /// Return what happens to the existing files when a person picks the release.
        /// The copy comes from the release name, and we decide again at the import,
        /// with the picture size of the file.
        /// </summary>
        ReleaseMultifileResource GetPreview(RemoteMovie remoteMovie);
    }

    public class ReleasePreview : IReleasePreview
    {
        private readonly IMovieVersionDecisions _decisions;
        private readonly ICopyListService _copyListService;

        public ReleasePreview(IMovieVersionDecisions decisions, ICopyListService copyListService)
        {
            _decisions = decisions;
            _copyListService = copyListService;
        }

        public ReleaseMultifileResource GetPreview(RemoteMovie remoteMovie)
        {
            if (remoteMovie.Movie == null || remoteMovie.ParsedMovieInfo?.Quality == null)
            {
                return null;
            }

            var criteria = new MovieSearchCriteria { Movie = remoteMovie.Movie, InteractiveSearch = true, UserInvokedSearch = true };
            var decision = _decisions.DecideGrab(remoteMovie, new ReleaseDecisionInformation(false, criteria));

            return new ReleaseMultifileResource
            {
                Outcome = GetOutcome(decision),
                CopyId = _copyListService.Get().GetCopyId(remoteMovie.ParsedMovieInfo.Quality),
                Replaces = decision.Replaces.Select(r => r.RelativePath).ToList(),
                Message = decision.Message
            };
        }

        private static ReleaseOutcome GetOutcome(ReplacementDecision decision)
        {
            if (decision.IsRefused)
            {
                return ReleaseOutcome.Refuse;
            }

            return decision.Replaces.Any() ? ReleaseOutcome.Replace : ReleaseOutcome.Add;
        }
    }
}
