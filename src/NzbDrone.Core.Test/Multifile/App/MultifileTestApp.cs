using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NzbDrone.Common.Disk;
using NzbDrone.Core.Datastore;
using NzbDrone.Core.DecisionEngine;
using NzbDrone.Core.Download;
using NzbDrone.Core.Download.TrackedDownloads;
using NzbDrone.Core.History;
using NzbDrone.Core.IndexerSearch.Definitions;
using NzbDrone.Core.Languages;
using NzbDrone.Core.Lifecycle;
using NzbDrone.Core.MediaFiles;
using NzbDrone.Core.MediaFiles.Commands;
using NzbDrone.Core.MediaFiles.MovieImport;
using NzbDrone.Core.MediaFiles.MovieImport.Manual;
using NzbDrone.Core.Messaging.Commands;
using NzbDrone.Core.Movies;
using NzbDrone.Core.Movies.Commands;
using NzbDrone.Core.Multifile.Movies;
using NzbDrone.Core.Organizer;
using NzbDrone.Core.Parser;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Profiles.Qualities;

namespace NzbDrone.Core.Test.Multifile
{
    public sealed partial class MultifileTestApp
    {
        public const string DatabaseName = "radarr.db";
        public const string RestoreName = "radarr.restore";

        /// <summary>Formats for the names of video files. In the second one, every file of a movie has the same name.</summary>
        public static readonly string[] NamingFormats = { "{Movie Title} ({Release Year}) {Quality Full}{-Release Group}", "{Movie Title} ({Release Year})", "{Movie Title} {Quality Title}" };

        public IMovieVersionEditor Editor => Get<IMovieVersionEditor>();

        /// <summary>Remove the movie and add it again with another id, while an import is open.</summary>
        public static string GetSqlToAddOwnerAgain(Owner owner, int newId)
        {
            return $@"DELETE FROM ""MovieFiles""; UPDATE ""Movies"" SET ""Id"" = {newId}, ""MovieFileId"" = 0 WHERE ""Id"" = {owner.Id}";
        }

        public static string GetSqlToGiveMainFileTo(Owner owner, Owner otherOwner)
        {
            return $@"UPDATE ""Movies"" SET ""MovieFileId"" = (SELECT ""Id"" FROM ""MovieFiles"") WHERE ""Id"" = {otherOwner.Id};
                      UPDATE ""Movies"" SET ""MovieFileId"" = 0 WHERE ""Id"" = {owner.Id};
                      UPDATE ""MovieFiles"" SET ""MovieId"" = {otherOwner.Id}";
        }

        public void SetNaming(string format)
        {
            var naming = Get<INamingConfigService>().GetConfig();

            naming.RenameMovies = true;
            naming.StandardMovieFormat = format;
            Get<INamingConfigService>().Save(naming);
        }

        public Owner AddOwner(QualityProfile profile, string title = "Quiet Harbour")
        {
            return AddMovie(profile, title);
        }

        /// <summary>Return whether we keep the file until a person changes that.</summary>
        public bool IsKept(OwnerVersion version)
        {
            return !version.IsReplaceable;
        }

        public List<int> GetMainFileOwnerIds()
        {
            return Get<IMediaFileRepository>().All().Select(f => f.MovieId).ToList();
        }

        /// <summary>Return the main files and the links to them, one line each.</summary>
        public List<string> GetOfficialRows()
        {
            var files = Get<IMediaFileRepository>().All().OrderBy(f => f.Id).Select(f => $"File {f.Id} of {f.MovieId}: {f.RelativePath}, {f.Size}");
            var movies = Get<IMovieRepository>().All().OrderBy(m => m.Id).Select(m => $"Movie {m.Id}: {m.MovieFileId}");

            return files.Concat(movies).ToList();
        }

        public void Rename(Owner owner)
        {
            Get<IExecute<RenameMovieCommand>>().Execute(new RenameMovieCommand { MovieIds = new List<int> { owner.Id } });
        }

        public Movie AddMovie(QualityProfile profile, string title = "Quiet Harbour", int year = 2019)
        {
            var metadata = Get<IMovieMetadataRepository>().Insert(new MovieMetadata
            {
                TmdbId = Get<IMovieMetadataRepository>().All().Select(m => m.TmdbId).DefaultIfEmpty().Max() + 1,
                Title = title,
                CleanTitle = title.CleanMovieTitle(),
                CleanOriginalTitle = title.CleanMovieTitle(),
                Year = year,
                Runtime = 120,
                Images = new List<MediaCover.MediaCover>(),
                Genres = new List<string>(),
                Status = MovieStatusType.Released
            });

            var movie = Get<IMovieRepository>().Insert(new Movie
            {
                MovieMetadataId = metadata.Id,
                Path = Path.Combine(LibraryFolder, $"{title} ({year})"),
                QualityProfileId = profile.Id,
                Monitored = true
            });

            return GetMovie(movie.Id);
        }

        public Movie GetMovie(int id)
        {
            return Get<IMovieService>().GetMovie(id);
        }

        public List<MovieVersion> GetVersions(Movie movie)
        {
            return Get<IMovieVersionReader>().GetVersions(GetMovie(movie.Id));
        }

        public string Grab(Movie movie, TestRelease release, ReleaseSourceType source)
        {
            var downloadId = Guid.NewGuid().ToString("N").ToUpperInvariant();
            var history = new MovieHistory
            {
                EventType = MovieHistoryEventType.Grabbed,
                Date = DateTime.UtcNow,
                MovieId = movie.Id,
                SourceTitle = release.Title,
                Quality = QualityParser.ParseQuality(release.Title),
                Languages = new List<Language> { Language.English },
                DownloadId = downloadId
            };

            history.Data.Add(MovieHistory.RELEASE_SOURCE, source.ToString());
            Get<IHistoryRepository>().Insert(history);

            return downloadId;
        }

        public void ManualImport(Movie movie, ImportMode mode, params string[] paths)
        {
            ManualImportFrom(null, movie, mode, paths);
        }

        /// <summary>Import files that a person selected in the queue, from a finished download.</summary>
        public void ManualImportFromDownload(Movie movie, TestRelease release, string folder, params string[] paths)
        {
            var item = new DownloadClientItem
            {
                DownloadId = Grab(movie, release, ReleaseSourceType.InteractiveSearch),
                Title = release.Title,
                OutputPath = new OsPath(folder),
                CanMoveFiles = true,
                Status = DownloadItemStatus.Completed,
                DownloadClientInfo = new DownloadClientItemClientInfo { Name = "Test", Type = "Test" }
            };

            var trackedDownload = Get<ITrackedDownloadService>().TrackDownload(new DownloadClientDefinition { Id = 1, Name = "Test" }, item);
            trackedDownload.ImportItem = item;

            ManualImportFrom(item.DownloadId, movie, ImportMode.Auto, paths);
        }

        private void ManualImportFrom(string downloadId, Movie movie, ImportMode mode, string[] paths)
        {
            Get<IExecute<ManualImportCommand>>().Execute(new ManualImportCommand
            {
                ImportMode = mode,
                Files = paths.Select(path => new ManualImportFile
                {
                    Path = path,
                    MovieId = movie.Id,
                    DownloadId = downloadId,
                    Quality = QualityParser.ParseQuality(Path.GetFileNameWithoutExtension(path)),
                    Languages = new List<Language> { Language.English },
                    ReleaseGroup = ReleaseGroupParser.ParseReleaseGroup(path)
                }).ToList()
            });
        }

        public void Scan(Movie movie)
        {
            Get<IDiskScanService>().Scan(GetMovie(movie.Id));
        }

        public List<Owner> GetOwners()
        {
            return Get<IMovieService>().GetAllMovies().OrderBy(m => m.Id).ToList();
        }

        public void MoveOwner(Owner owner, string destination)
        {
            Get<IExecute<MoveMovieCommand>>().Execute(new MoveMovieCommand { MovieId = owner.Id, SourcePath = GetMovie(owner.Id).Path, DestinationPath = destination });
        }

        public void RemoveOwner(Owner owner, bool deleteFiles)
        {
            Get<IMovieService>().DeleteMovie(owner.Id, deleteFiles);
            WaitUntilIdle();
        }

        /// <summary>Delete the main file as the official API does for a person.</summary>
        public void DeleteMainFile(Movie movie, MovieVersion version = null)
        {
            var currentMovie = GetMovie(movie.Id);

            Get<IDeleteMediaFiles>().DeleteMovieFile(currentMovie, Get<IMediaFileService>().GetMovie(version?.OfficialFile.Id ?? currentMovie.MovieFileId));
        }

        /// <summary>Return the reasons why a release is rejected. The list is empty for a release that would be grabbed.</summary>
        public List<string> GetRejections(TestRelease release, bool isPicked = false)
        {
            var report = new ReleaseInfo
            {
                Title = release.Title,
                Size = 4_000_000_000,
                PublishDate = DateTime.UtcNow.AddDays(-1),
                Guid = Guid.NewGuid().ToString(),
                DownloadProtocol = NzbDrone.Core.Indexers.DownloadProtocol.Torrent,
                IndexerId = 0
            };

            var movie = Get<IMovieService>().GetAllMovies().First(m => release.Title.StartsWith(m.Title.Replace(' ', '.')));
            var criteria = new MovieSearchCriteria { Movie = movie, InteractiveSearch = isPicked, UserInvokedSearch = isPicked, SceneTitles = new List<string> { movie.Title } };
            var decision = Get<IMakeDownloadDecision>().GetSearchDecision(new List<ReleaseInfo> { report }, criteria).Single();

            return decision.Rejections.Select(r => r.Message).ToList();
        }

        private static void PrepareProfile(QualityProfile profile)
        {
            profile.Language = Language.Any;
        }

        private void Start()
        {
            Publish<MovieStartupService, ApplicationStartingEvent>(new ApplicationStartingEvent());
        }

        private void DecorateOfficialRepositories(FaultInjector faults)
        {
            Decorate<IMediaFileRepository>(faults);
            Decorate<IMainMovieFileRepository>(faults);
            Decorate<IMovieRepository>(faults);
        }

        private List<ImportResult> ProcessDownload(string folder, Owner owner, DownloadClientItem item)
        {
            return Get<IDownloadedMovieImportService>().ProcessPath(folder, ImportMode.Auto, GetMovie(owner.Id), item);
        }
    }
}
