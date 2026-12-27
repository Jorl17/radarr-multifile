using System.Collections.Generic;
using System.IO;
using System.Linq;
using DryIoc;
using FluentAssertions;
using Moq;
using NUnit.Framework;
using NzbDrone.Core.Download;
using NzbDrone.Core.Housekeeping;
using NzbDrone.Core.IndexerSearch;
using NzbDrone.Core.MediaFiles.MovieImport;
using NzbDrone.Core.Messaging.Commands;
using NzbDrone.Core.Movies;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Profiles.Qualities;
using NzbDrone.Test.Common;

namespace NzbDrone.Core.Test.Multifile
{
    /// <summary>What can happen between the grab of a release and its import, and after it.</summary>
    [TestFixture]
    [NonParallelizable]
    public class DownloadSequenceFixture : TestBase
    {
        private MultifileTestApp _app;
        private QualityProfile _profile;
        private Movie _movie;

        [SetUp]
        public void SetUp()
        {
            _app = new MultifileTestApp(TempFolder);
            _profile = _app.Configure();
            _movie = _app.AddMovie(_profile);
        }

        [TearDown]
        public void TearDown()
        {
            _app.Dispose();
        }

        [TestCase(true)]
        [TestCase(false)]
        public void should_keep_a_file_that_a_person_added_during_an_automatic_download(bool isScanned)
        {
            var release = TestRelease.Create("1080p.BluRay");
            var downloadId = _app.Grab(_movie, release, ReleaseSourceType.Rss);
            var added = TestRelease.Create("1080p.WEB-DL", "PERSON");
            added.WriteTo(_app.PathOf(_movie, added.Title + ".mkv"));

            if (isScanned)
            {
                _app.Scan(_movie);
            }

            var results = _app.ImportExistingDownload(_movie, release, release.CreateIn(_app.DownloadFolder), downloadId);

            results.Single().Result.Should().Be(ImportResultType.Rejected);
            LibraryState.ReadVideos(_movie.Path).Should().BeEquivalentTo(added.Content);
            LibraryState.ReadVideos(_app.DownloadFolder).Should().BeEquivalentTo(release.Content);
        }

        [Test]
        public void should_add_a_picked_release_after_a_restart()
        {
            var hd = TestRelease.Create("1080p.BluRay");
            var uhd = TestRelease.Create("2160p.BluRay");
            _app.ImportDownload(_movie, hd, ReleaseSourceType.Rss);
            var downloadId = _app.Grab(_movie, uhd, ReleaseSourceType.InteractiveSearch);

            _app.Dispose();
            _app = new MultifileTestApp(TempFolder);
            var results = _app.ImportExistingDownload(_movie, uhd, uhd.CreateIn(_app.DownloadFolder), downloadId);

            results.Single().Errors.Should().BeEmpty();
            LibraryState.ReadVideos(_movie.Path).Should().BeEquivalentTo(hd.Content, uhd.Content);
        }

        [Test]
        public void should_refuse_a_proper_when_upgrades_are_off()
        {
            var first = TestRelease.Create("1080p.BluRay");
            var proper = TestRelease.Create("PROPER.1080p.BluRay");
            _app.ImportDownload(_movie, first, ReleaseSourceType.Rss);

            _app.GetRejections(proper).Should().BeEmpty();
            SetUpgrades(false);

            _app.GetRejections(proper).Should().NotBeEmpty();
            _app.ImportDownload(_movie, proper, ReleaseSourceType.Rss).Single().Result.Should().Be(ImportResultType.Rejected);
            LibraryState.ReadVideos(_movie.Path).Should().BeEquivalentTo(first.Content);
        }

        [Test]
        public void should_import_a_download_only_once()
        {
            var release = TestRelease.Create("1080p.BluRay");
            var downloadId = _app.Grab(_movie, release, ReleaseSourceType.InteractiveSearch);
            var path = release.CreateIn(_app.DownloadFolder);
            _app.ImportExistingDownload(_movie, release, path, downloadId, false).Single().Errors.Should().BeEmpty();

            var results = _app.ImportExistingDownload(_movie, release, path, downloadId, false);

            results.Should().OnlyContain(r => r.Result == ImportResultType.Rejected);
            LibraryState.ReadVideos(_movie.Path).Should().BeEquivalentTo(release.Content);
        }

        [Test]
        public void should_import_the_rest_of_a_download_again_after_an_error()
        {
            var release = TestRelease.Create("1080p.BluRay");
            var downloadId = _app.Grab(_movie, release, ReleaseSourceType.InteractiveSearch);
            var path = release.CreateIn(_app.DownloadFolder);
            Directory.Move(_app.RecycleBin, _app.RecycleBin + ".away");
            _app.ImportDownload(_movie, TestRelease.Create("1080p.WEB-DL"), ReleaseSourceType.Rss);
            _app.ImportExistingDownload(_movie, release, path, downloadId, false).Single().Result.Should().NotBe(ImportResultType.Imported);

            Directory.Move(_app.RecycleBin + ".away", _app.RecycleBin);
            var results = _app.ImportExistingDownload(_movie, release, path, downloadId, false);

            results.Single().Errors.Should().BeEmpty();
            LibraryState.ReadVideos(_movie.Path).Should().BeEquivalentTo(release.Content);
        }

        [Test]
        public void should_keep_every_version_during_housekeeping()
        {
            var contents = new List<string>();

            foreach (var release in new[] { TestRelease.Create("720p.BluRay"), TestRelease.Create("1080p.BluRay"), TestRelease.Create("2160p.BluRay") })
            {
                _app.ImportDownload(_movie, release, ReleaseSourceType.InteractiveSearch).Single().Errors.Should().BeEmpty();
                contents.Add(release.Content);
            }

            var before = Describe();

            _app.Get<IExecute<HousekeepingCommand>>().Execute(new HousekeepingCommand());
            _app.Scan(_movie);

            before.Should().HaveCountGreaterThan(1);
            Describe().Should().BeEquivalentTo(before);
            LibraryState.ReadVideos(_movie.Path).Concat(LibraryState.ReadVideos(_app.RecycleBin)).Should().BeEquivalentTo(contents);
            LibraryState.ShouldBeConsistent(_app, _movie, "after housekeeping");
        }

        [TestCase(ReleaseSourceType.InteractiveSearch, false)]
        [TestCase(ReleaseSourceType.Rss, true)]
        public void should_search_again_only_when_an_automatic_release_fails(ReleaseSourceType source, bool isSearching)
        {
            _app.Dispose();
            var commands = new Mock<IManageCommandQueue>();
            _app = new MultifileTestApp(TempFolder, replaceServices: c => c.RegisterInstance(commands.Object, IfAlreadyRegistered.Replace));

            _app.Publish<RedownloadFailedDownloadService, DownloadFailedEvent>(new DownloadFailedEvent { MovieId = _movie.Id, ReleaseSource = source });

            commands.Verify(c => c.Push(It.Is<MoviesSearchCommand>(m => m.MovieIds.Contains(_movie.Id)), It.IsAny<CommandPriority>(), It.IsAny<CommandTrigger>()), Times.Exactly(isSearching ? 1 : 0));
        }

        private List<(string RelativePath, bool IsMain, bool IsReplaceable, int? CopyId)> Describe()
        {
            return _app.GetVersions(_movie).Select(v => (v.RelativePath, v.IsMain, v.IsReplaceable, v.CopyId)).ToList();
        }

        private void SetUpgrades(bool isAllowed)
        {
            _profile.UpgradeAllowed = isAllowed;
            _app.Get<IQualityProfileService>().Update(_profile);
        }
    }
}
