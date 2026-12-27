using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DryIoc;
using FluentAssertions;
using Moq;
using NUnit.Framework;
using NzbDrone.Common.Disk;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.ImportLists;
using NzbDrone.Core.ImportLists.ImportListMovies;
using NzbDrone.Core.Messaging.Commands;
using NzbDrone.Core.Movies;
using NzbDrone.Core.Multifile.Files;
using NzbDrone.Core.Multifile.Movies;
using NzbDrone.Core.Multifile.Storage;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Test.Common;

namespace NzbDrone.Core.Test.Multifile
{
    /// <summary>A list sync that removes a movie, with the setting that also deletes its files.</summary>
    [TestFixture]
    [NonParallelizable]
    public class ImportListFixture : TestBase
    {
        [Test]
        public void should_recycle_the_files_when_all_are_replaceable()
        {
            Sync((_, _) => { });

            LibraryVideos().Should().BeEmpty();
            LibraryState.ReadVideos(Path.Combine(TempFolder, "bin")).Should().HaveCount(2);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void should_leave_the_files_when_one_version_is_kept(bool isMain)
        {
            Sync((app, movie) => app.Editor.SetKeep(movie.Id, app.GetVersions(movie).Single(v => v.IsMain == isMain).RelativePath, true));

            LibraryVideos().Should().HaveCount(2);
        }

        [TestCase("Unknown.mkv")]
        [TestCase("Featurettes/Making of.mkv")]
        public void should_leave_the_files_when_the_folder_has_an_unknown_video(string path)
        {
            Sync((app, movie) => TestRelease.Create("1080p.HDTV").WriteTo(app.PathOf(movie, path)));

            LibraryVideos().Should().HaveCount(3);
        }

        [Test]
        public void should_leave_the_files_when_an_import_is_open()
        {
            Sync((app, movie) => TestRelease.Create("1080p.HDTV").WriteTo(app.PathOf(movie, Path.Combine(ReplacementRecordStore.FolderName, "1.json"))));

            LibraryVideos().Should().HaveCount(2);
        }

        [Test]
        public void should_leave_the_files_when_the_first_scan_has_not_finished()
        {
            Sync((app, _) => app.Get<IMultifileStateRepository>().SetValue(MultifileStateKind.FirstScan, "{}"));

            LibraryVideos().Should().HaveCount(2);
        }

        [Test]
        public void should_leave_the_files_without_a_recycle_bin()
        {
            Sync((app, _) => app.Get<IConfigService>().RecycleBin = string.Empty);

            LibraryVideos().Should().HaveCount(2);
        }

        [Test]
        public void should_leave_the_files_when_the_library_is_not_mounted_during_the_sync()
        {
            var library = Path.Combine(TempFolder, "library");

            Sync((_, _) =>
            {
                Directory.Move(library, library + "-disk");
                Directory.CreateDirectory(library);
            });

            Directory.EnumerateFileSystemEntries(library).Should().BeEmpty();
            LibraryState.ReadVideos(library + "-disk").Should().HaveCount(2);
        }

        [Test]
        public void should_leave_a_folder_that_changed_after_the_check_of_the_sync()
        {
            using var app = new MultifileTestApp(TempFolder);
            var movie = app.AddMovie(app.Configure());
            app.ImportDownload(movie, TestRelease.Create("1080p.WEB-DL"), ReleaseSourceType.Rss);

            app.Get<IMovieFileProtection>().MustKeepFiles(movie).Should().BeFalse();
            TestRelease.Create("1080p.HDTV").WriteTo(app.PathOf(movie, "New.mkv"));
            app.RemoveOwner(movie, true);

            LibraryVideos().Should().HaveCount(2);
        }

        [Test]
        public void should_leave_the_folder_of_a_movie_that_was_added_again_during_the_delete_of_another_one()
        {
            var faults = new FaultInjector();

            using var app = new MultifileTestApp(TempFolder, faults);
            var profile = app.Configure();
            var movies = new[] { "Quiet Harbour", "Second Lake" }.Select(title => app.AddMovie(profile, title)).ToList();
            movies.ForEach(movie => TestRelease.Create("1080p.HDTV").WriteTo(app.PathOf(movie, "Video.mkv")));

            faults.RunBeforeCall(nameof(IDiskProvider.FolderSetLastWriteTime), 1, () => app.AddMovie(profile, "Second Lake"));
            faults.IsActive = true;
            app.Get<IMovieService>().DeleteMovies(movies.Select(m => m.Id).ToList(), true);
            app.WaitUntilIdle();
            faults.IsActive = false;

            app.GetOwners().Should().ContainSingle();
            LibraryState.ReadVideos(movies[1].Path).Should().ContainSingle();
        }

        [Test]
        public void should_delete_the_other_folders_when_one_is_in_use()
        {
            using var app = new MultifileTestApp(TempFolder);
            var profile = app.Configure();
            var movies = new[] { "Quiet Harbour", "Second Lake", "Third Hill" }.Select(title => app.AddMovie(profile, title)).ToList();
            movies.ForEach(movie => TestRelease.Create("1080p.HDTV").WriteTo(app.PathOf(movie, "Video.mkv")));
            var otherMovie = app.AddMovie(profile, "Fourth Bay");
            otherMovie.Path = Path.Combine(movies[1].Path, "Inside");
            app.Get<IMovieService>().UpdatePath(otherMovie);

            app.Get<IMovieService>().DeleteMovies(movies.Select(m => m.Id).ToList(), true);
            app.WaitUntilIdle();

            movies.Select(m => Directory.Exists(m.Path)).Should().Equal(false, true, false);
        }

        /// <summary>
        /// Import two replaceable files, change something and run a sync with a list
        /// that does not contain the movie. The app deletes files in the background,
        /// so it has stopped when this method returns.
        /// </summary>
        private void Sync(Action<MultifileTestApp, Movie> change)
        {
            var lists = new Mock<IFetchAndParseImportList>();
            lists.Setup(l => l.Fetch()).Returns(new ImportListFetchResult(new List<ImportListMovie>(), false) { SyncedLists = 1 });

            var factory = new Mock<IImportListFactory>();
            factory.Setup(f => f.Enabled(It.IsAny<bool>())).Returns(new List<IImportList> { Mock.Of<IImportList>() });

            using var app = new MultifileTestApp(TempFolder, replaceServices: container =>
            {
                container.RegisterInstance(factory.Object, IfAlreadyRegistered.Replace);
                container.RegisterInstance(lists.Object, IfAlreadyRegistered.Replace);
            });

            var movie = app.AddMovie(app.Configure());
            app.ImportDownload(movie, TestRelease.Create("1080p.WEB-DL"), ReleaseSourceType.Rss);
            app.ImportDownload(movie, TestRelease.Create("2160p.WEB-DL"), ReleaseSourceType.InteractiveSearch);
            app.GetVersions(movie).Should().HaveCount(2).And.OnlyContain(v => v.IsReplaceable);
            app.Get<IConfigService>().ListSyncLevel = "removeAndDelete";
            change(app, movie);

            app.Get<IExecute<ImportListSyncCommand>>().Execute(new ImportListSyncCommand());

            app.Get<IMovieRepository>().All().Should().BeEmpty();
        }

        private List<string> LibraryVideos()
        {
            return LibraryState.ReadVideos(Path.Combine(TempFolder, "library"));
        }
    }
}
