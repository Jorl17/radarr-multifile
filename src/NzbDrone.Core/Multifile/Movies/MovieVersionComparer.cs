using System.Collections.Generic;
using System.Linq;
using NzbDrone.Core.DecisionEngine;
using NzbDrone.Core.DecisionEngine.Specifications;
using NzbDrone.Core.DecisionEngine.Specifications.RssSync;
using NzbDrone.Core.MediaFiles.MovieImport.Specifications;
using NzbDrone.Core.Movies;
using NzbDrone.Core.Multifile.Copies;
using NzbDrone.Core.Multifile.Decisions;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Profiles.Qualities;

namespace NzbDrone.Core.Multifile.Movies
{
    public interface IMovieVersionComparerFactory
    {
        IVersionComparer ForGrab(RemoteMovie remoteMovie, ReleaseDecisionInformation information);
        IVersionComparer ForImport(LocalMovie localMovie);
    }

    /// <summary>
    /// Makes comparers that call the official specifications. We call them with a
    /// copy of the movie, in which the main file is the version to compare with and
    /// the profile has the settings of its copy.
    /// </summary>
    public class MovieVersionComparerFactory : IMovieVersionComparerFactory
    {
        private readonly UpgradeDiskSpecification _upgradeDiskSpecification;
        private readonly UpgradeAllowedSpecification _upgradeAllowedSpecification;
        private readonly ProperSpecification _properSpecification;
        private readonly RepackSpecification _repackSpecification;
        private readonly UpgradeSpecification _importUpgradeSpecification;
        private readonly IProfileCopies _profileCopies;

        public MovieVersionComparerFactory(UpgradeDiskSpecification upgradeDiskSpecification,
                                           UpgradeAllowedSpecification upgradeAllowedSpecification,
                                           ProperSpecification properSpecification,
                                           RepackSpecification repackSpecification,
                                           UpgradeSpecification importUpgradeSpecification,
                                           IProfileCopies profileCopies)
        {
            _upgradeDiskSpecification = upgradeDiskSpecification;
            _upgradeAllowedSpecification = upgradeAllowedSpecification;
            _properSpecification = properSpecification;
            _repackSpecification = repackSpecification;
            _importUpgradeSpecification = importUpgradeSpecification;
            _profileCopies = profileCopies;
        }

        public IVersionComparer ForGrab(RemoteMovie remoteMovie, ReleaseDecisionInformation information)
        {
            var localMovie = new LocalMovie
            {
                Movie = remoteMovie.Movie,
                Quality = remoteMovie.ParsedMovieInfo.Quality,
                CustomFormats = remoteMovie.CustomFormats,
                CustomFormatScore = remoteMovie.CustomFormatScore
            };

            return new Comparer(this, remoteMovie, localMovie, information, true);
        }

        public IVersionComparer ForImport(LocalMovie localMovie)
        {
            var remoteMovie = new RemoteMovie
            {
                Movie = localMovie.Movie,
                ParsedMovieInfo = new ParsedMovieInfo { Quality = localMovie.Quality, ReleaseGroup = localMovie.ReleaseGroup },
                CustomFormats = localMovie.CustomFormats,
                CustomFormatScore = localMovie.CustomFormatScore
            };

            return new Comparer(this, remoteMovie, localMovie, new ReleaseDecisionInformation(), false);
        }

        private Movie CreateMovieWith(Movie movie, MovieVersion version, QualityProfile profile)
        {
            var copy = new Movie
            {
                Id = movie.Id,
                MovieMetadataId = movie.MovieMetadataId,
                MovieMetadata = movie.MovieMetadata,
                Path = movie.Path,
                Tags = movie.Tags,
                Monitored = movie.Monitored,
                MinimumAvailability = movie.MinimumAvailability,
                Added = movie.Added,
                QualityProfileId = movie.QualityProfileId,
                QualityProfile = profile,

                // The specifications skip the comparison when the movie has no file id,
                // and an extra version has none.
                MovieFileId = version.OfficialFile?.Id ?? int.MaxValue
            };

            copy.MovieFile = MovieFileMapper.ToMovieFile(version.StoredFile, copy);

            return copy;
        }

        private sealed class Comparer : IVersionComparer
        {
            private readonly MovieVersionComparerFactory _factory;
            private readonly RemoteMovie _remoteMovie;
            private readonly LocalMovie _localMovie;
            private readonly ReleaseDecisionInformation _information;
            private readonly bool _isGrab;

            public Comparer(MovieVersionComparerFactory factory, RemoteMovie remoteMovie, LocalMovie localMovie, ReleaseDecisionInformation information, bool isGrab)
            {
                _factory = factory;
                _remoteMovie = remoteMovie;
                _localMovie = localMovie;
                _information = information;
                _isGrab = isGrab;
            }

            public string GetUpgradeRejection(ExistingVersion existing)
            {
                var movie = CreateMovie(existing);

                if (!movie.QualityProfile.UpgradeAllowed)
                {
                    return "Upgrades are off for this copy in the quality profile";
                }

                var remoteMovie = new RemoteMovie
                {
                    Movie = movie,
                    Release = _remoteMovie.Release,
                    ParsedMovieInfo = _remoteMovie.ParsedMovieInfo,
                    CustomFormats = _remoteMovie.CustomFormats,
                    CustomFormatScore = _remoteMovie.CustomFormatScore,
                    Languages = _remoteMovie.Languages
                };

                return Evaluate(remoteMovie).FirstOrDefault(decision => !decision.Accepted)?.Message;
            }

            public string GetLowerReason(ExistingVersion existing)
            {
                var localMovie = new LocalMovie
                {
                    Movie = CreateMovie(existing),
                    Path = _localMovie.Path,
                    Quality = _localMovie.Quality,
                    CustomFormats = _localMovie.CustomFormats,
                    CustomFormatScore = _localMovie.CustomFormatScore,
                    OriginalFileNameCustomFormats = _localMovie.OriginalFileNameCustomFormats,
                    OriginalFileNameCustomFormatScore = _localMovie.OriginalFileNameCustomFormatScore
                };

                var decision = _factory._importUpgradeSpecification.IsSatisfiedBy(localMovie, null);

                return decision.Accepted ? null : decision.Message;
            }

            private Movie CreateMovie(ExistingVersion existing)
            {
                var profile = _factory._profileCopies.GetProfileFor(_localMovie.Movie.QualityProfile, existing.CopyId.Value);

                return _factory.CreateMovieWith(_localMovie.Movie, (MovieVersion)existing, profile);
            }

            private IEnumerable<DownloadSpecDecision> Evaluate(RemoteMovie remoteMovie)
            {
                yield return _factory._upgradeDiskSpecification.IsSatisfiedBy(remoteMovie, _information);
                yield return _factory._upgradeAllowedSpecification.IsSatisfiedBy(remoteMovie, _information);

                if (_isGrab)
                {
                    yield return _factory._properSpecification.IsSatisfiedBy(remoteMovie, _information);
                    yield return _factory._repackSpecification.IsSatisfiedBy(remoteMovie, _information);
                }
            }
        }
    }
}
