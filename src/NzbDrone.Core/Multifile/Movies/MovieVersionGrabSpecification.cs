using NzbDrone.Core.DecisionEngine;
using NzbDrone.Core.DecisionEngine.Specifications;
using NzbDrone.Core.Multifile.Decisions;
using NzbDrone.Core.Parser.Model;

namespace NzbDrone.Core.Multifile.Movies
{
    /// <summary>
    /// Compare a release with the existing versions of the movie. This check takes
    /// the place of the official checks that only look at the main file.
    /// </summary>
    public class MovieVersionGrabSpecification : IDownloadDecisionEngineSpecification
    {
        private readonly IMovieVersionDecisions _decisions;

        public MovieVersionGrabSpecification(IMovieVersionDecisions decisions)
        {
            _decisions = decisions;
        }

        public SpecificationPriority Priority => SpecificationPriority.Disk;
        public RejectionType Type => RejectionType.Permanent;

        public DownloadSpecDecision IsSatisfiedBy(RemoteMovie subject, ReleaseDecisionInformation information)
        {
            var decision = _decisions.DecideGrab(subject, information);

            return decision.IsRefused
                ? DownloadSpecDecision.Reject(GetReason(decision.Reason), decision.Message)
                : DownloadSpecDecision.Accept();
        }

        private static DownloadRejectionReason GetReason(RefusalReason reason)
        {
            return reason switch
            {
                RefusalReason.UnknownCopy => DownloadRejectionReason.QualityNotWanted,
                RefusalReason.NotAnUpgrade => DownloadRejectionReason.DiskHigherPreference,
                _ => DownloadRejectionReason.DiskUpgradesNotAllowed
            };
        }
    }
}
