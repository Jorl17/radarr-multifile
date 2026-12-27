using System.Collections.Generic;
using System.IO;
using System.Linq;
using NLog;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.Movies;
using NzbDrone.Core.Multifile.Files;
using NzbDrone.Core.Profiles.Qualities;
using NzbDrone.Core.Qualities;

namespace NzbDrone.Core.Multifile.Movies
{
    public interface IPrepareForOfficialService
    {
        /// <summary>
        /// Change the settings with which the official build would replace or delete
        /// files, because Keep has no effect there. Throw when no recycle bin is set.
        /// </summary>
        PrepareForOfficialResult Prepare();
    }

    public class PrepareForOfficialResult
    {
        public List<string> Changes { get; set; }

        /// <summary>The full paths of the extra versions, which are not listed in the official build.</summary>
        public List<string> ExtraFiles { get; set; }
    }

    public class PrepareForOfficialService : IPrepareForOfficialService
    {
        private const string RemoveAndDelete = "removeAndDelete";
        private const string RemoveAndKeep = "removeAndKeep";

        private readonly IConfigService _configService;
        private readonly IQualityProfileService _qualityProfileService;
        private readonly IMovieRepository _movieRepository;
        private readonly IMovieVersionReader _versionReader;
        private readonly IReplacementOperations _operations;
        private readonly IRecycleBinPaths _recycleBinPaths;
        private readonly Logger _logger;

        public PrepareForOfficialService(IConfigService configService,
                                         IQualityProfileService qualityProfileService,
                                         IMovieRepository movieRepository,
                                         IMovieVersionReader versionReader,
                                         IReplacementOperations operations,
                                         IRecycleBinPaths recycleBinPaths,
                                         Logger logger)
        {
            _configService = configService;
            _qualityProfileService = qualityProfileService;
            _movieRepository = movieRepository;
            _versionReader = versionReader;
            _operations = operations;
            _recycleBinPaths = recycleBinPaths;
            _logger = logger;
        }

        public PrepareForOfficialResult Prepare()
        {
            if (_recycleBinPaths.Find() == null)
            {
                throw new MultifileConflictException("Set a recycle bin first. Without it, the official build deletes files permanently");
            }

            var movies = _movieRepository.All().ToList();
            var unfinished = movies.FirstOrDefault(m => _operations.HasUnfinished(m.Path));

            if (unfinished != null)
            {
                throw new MultifileConflictException($"An import of '{unfinished.Title}' is not finished. Wait for it or scan the movie first");
            }

            var changes = new List<string>();

            foreach (var profile in _qualityProfileService.All().Where(p => p.UpgradeAllowed))
            {
                profile.UpgradeAllowed = false;
                _qualityProfileService.Update(profile);
                changes.Add($"Turned off upgrades in the quality profile '{profile.Name}'");
            }

            if (_configService.DownloadPropersAndRepacks != ProperDownloadTypes.DoNotPrefer)
            {
                _configService.DownloadPropersAndRepacks = ProperDownloadTypes.DoNotPrefer;
                changes.Add("Set propers and repacks to 'Do not Prefer'");
            }

            if (_configService.ListSyncLevel == RemoveAndDelete)
            {
                _configService.ListSyncLevel = RemoveAndKeep;
                changes.Add("Changed the clean library level of import lists so that files are kept");
            }

            _logger.Info("The settings are ready for the official build");

            return new PrepareForOfficialResult { Changes = changes, ExtraFiles = movies.SelectMany(GetExtraVersions).ToList() };
        }

        private IEnumerable<string> GetExtraVersions(Movie movie)
        {
            return _versionReader.GetVersions(movie).Where(v => !v.IsMain).Select(v => Path.Combine(movie.Path, v.RelativePath));
        }
    }
}
