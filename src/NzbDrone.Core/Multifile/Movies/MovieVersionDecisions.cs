using System.Collections.Generic;
using System.IO;
using System.Linq;
using NzbDrone.Common.Extensions;
using NzbDrone.Core.DecisionEngine;
using NzbDrone.Core.History;
using NzbDrone.Core.MediaFiles.MediaInfo;
using NzbDrone.Core.Movies;
using NzbDrone.Core.Multifile.Copies;
using NzbDrone.Core.Multifile.Decisions;
using NzbDrone.Core.Multifile.Files;
using NzbDrone.Core.Multifile.Storage;
using NzbDrone.Core.Parser.Model;

namespace NzbDrone.Core.Multifile.Movies
{
    public interface IMovieVersionDecisions
    {
        /// <summary>Decide about a release before we send it to the download client.</summary>
        ReplacementDecision DecideGrab(RemoteMovie remoteMovie, ReleaseDecisionInformation information);

        /// <summary>Decide about a file on disk, from the rows and files at this moment.</summary>
        ReplacementDecision DecideImport(LocalMovie localMovie);

        VersionSource GetSource(LocalMovie localMovie);
    }

    public class MovieVersionDecisions : IMovieVersionDecisions
    {
        private readonly IMovieRepository _movieRepository;
        private readonly IMovieVersionReader _versionReader;
        private readonly IMovieVersionComparerFactory _comparerFactory;
        private readonly IMultifileStateRepository _stateRepository;
        private readonly IHistoryRepository _historyRepository;
        private readonly IVideoFileInfoReader _videoFileInfoReader;
        private readonly IRecycleBinPaths _recycleBinPaths;
        private readonly IFirstScan _firstScan;
        private readonly ICopyRepository _copyRepository;

        public MovieVersionDecisions(IMovieRepository movieRepository,
                                     IMovieVersionReader versionReader,
                                     IMovieVersionComparerFactory comparerFactory,
                                     IMultifileStateRepository stateRepository,
                                     IHistoryRepository historyRepository,
                                     IVideoFileInfoReader videoFileInfoReader,
                                     IRecycleBinPaths recycleBinPaths,
                                     IFirstScan firstScan,
                                     ICopyRepository copyRepository)
        {
            _movieRepository = movieRepository;
            _versionReader = versionReader;
            _comparerFactory = comparerFactory;
            _stateRepository = stateRepository;
            _historyRepository = historyRepository;
            _videoFileInfoReader = videoFileInfoReader;
            _recycleBinPaths = recycleBinPaths;
            _firstScan = firstScan;
            _copyRepository = copyRepository;
        }

        public ReplacementDecision DecideGrab(RemoteMovie remoteMovie, ReleaseDecisionInformation information)
        {
            var isPicked = information.SearchCriteria is { InteractiveSearch: true };
            var copyId = _copyRepository.GetList().GetCopyId(remoteMovie.ParsedMovieInfo.Quality);

            if (isPicked && copyId == null)
            {
                // The picture size decides at the import. Until then we can only add the file.
                return ReplacementDecision.Add(ReplacementOutcome.Extra, false);
            }

            if (!isPicked && _firstScan.BlocksAutomaticGrab(remoteMovie.Movie.Id))
            {
                return ReplacementDecision.Refuse(RefusalReason.FirstScan, "The folder was not scanned yet, so it can contain files that are not in the library");
            }

            var request = CreateRequest(remoteMovie.Movie, isPicked ? VersionSource.PickedRelease : VersionSource.Automatic, copyId);

            return Decide(request, _comparerFactory.ForGrab(remoteMovie, information));
        }

        public ReplacementDecision DecideImport(LocalMovie localMovie)
        {
            var source = GetSource(localMovie);
            var request = CreateRequest(localMovie.Movie, source, GetCopyId(localMovie));

            if (source == VersionSource.AlreadyInFolder)
            {
                var ownPath = localMovie.Movie.Path.GetRelativePath(localMovie.Path);

                request.Existing.RemoveAll(e => RelativePaths.AreSame(e.RelativePath, ownPath));
            }

            foreach (var version in request.Existing)
            {
                var path = Path.Combine(localMovie.Movie.Path, version.RelativePath);

                version.IsFromSameCommand = localMovie.ManualImportBatch?.ImportedPaths.Contains(path) == true;
            }

            return Decide(request, _comparerFactory.ForImport(localMovie));
        }

        public VersionSource GetSource(LocalMovie localMovie)
        {
            if (localMovie.Movie.Path.IsParentPath(localMovie.Path))
            {
                return VersionSource.AlreadyInFolder;
            }

            if (localMovie.ManualImportBatch != null)
            {
                return VersionSource.ManualImport;
            }

            var downloadId = localMovie.DownloadItem?.DownloadId;

            if (downloadId.IsNullOrWhiteSpace())
            {
                return VersionSource.Automatic;
            }

            var lastGrab = _historyRepository.FindByDownloadId(downloadId)
                .Where(h => h.EventType == MovieHistoryEventType.Grabbed)
                .MaxBy(h => h.Date);

            return lastGrab?.Data.GetValueOrDefault(MovieHistory.RELEASE_SOURCE) == nameof(ReleaseSourceType.InteractiveSearch)
                ? VersionSource.PickedRelease
                : VersionSource.Automatic;
        }

        private ReplacementDecision Decide(ReplacementRequest request, IVersionComparer comparer)
        {
            var decision = ReplacementPolicy.Decide(request, comparer);

            if (decision.Replaces.Any() && _recycleBinPaths.Find() == null)
            {
                return ReplacementDecision.Refuse(RefusalReason.NoRecycleBin, "The new file would replace an existing one, and no recycle bin is available. Set one in the media management settings. When one is set, check that its disk is mounted. To use an emptied folder, remove its path, save, and enter it again");
            }

            return decision;
        }

        private ReplacementRequest CreateRequest(Movie movie, VersionSource source, int? copyId)
        {
            // The movie of a decision can be older than the last import.
            var currentMovie = _movieRepository.Get(movie.Id);
            var versions = _versionReader.GetVersions(currentMovie);

            return new ReplacementRequest
            {
                Items = new HashSet<int> { movie.Id },
                CopyId = copyId,
                Source = source,
                HasVanishedFile = _stateRepository.GetVanishedFiles(movie.Id).Values.Any(f => f.BlocksAutomatic),
                HasUnknownVideo = source == VersionSource.Automatic && _versionReader.GetUnknownVideos(currentMovie, versions).Any(),
                Existing = versions.Cast<ExistingVersion>().ToList()
            };
        }

        private int? GetCopyId(LocalMovie localMovie)
        {
            localMovie.MediaInfo ??= _videoFileInfoReader.GetMediaInfo(localMovie.Path);

            return _copyRepository.GetList().GetCopyId(localMovie.MediaInfo);
        }
    }
}
