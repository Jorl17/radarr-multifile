using System.IO;
using System.Linq;
using FluentAssertions;
using NUnit.Framework;
using NzbDrone.Core.MediaFiles.MovieImport;
using NzbDrone.Core.Movies;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Profiles.Qualities;
using NzbDrone.Test.Common;

namespace NzbDrone.Core.Test.Multifile
{
    [TestFixture]
    public class ReplacementFixture : TestBase
    {
        private MultifileTestApp _app;
        private Movie _movie;

        [SetUp]
        public void SetUp()
        {
            _app = new MultifileTestApp(TempFolder);
            _movie = _app.AddMovie(_app.Configure());
        }

        [TearDown]
        public void TearDown()
        {
            _app.Dispose();
        }

        [Test]
        public void should_import_the_first_file_as_a_replaceable_main_file()
        {
            var release = TestRelease.Create("1080p.BluRay");

            var results = _app.ImportDownload(_movie, release, ReleaseSourceType.Rss);

            results.Single().Errors.Should().BeEmpty();
            var version = _app.GetVersions(_movie).Single();
            version.IsMain.Should().BeTrue();
            version.IsReplaceable.Should().BeTrue();
            File.ReadAllText(_app.PathOf(_movie, version.RelativePath)).Should().Be(release.Content);
            _app.GetMovie(_movie.Id).MovieFileId.Should().Be(version.OfficialFile.Id);
        }

        [Test]
        public void should_add_a_picked_uhd_release_next_to_the_hd_file()
        {
            var hd = TestRelease.Create("1080p.BluRay");
            var uhd = TestRelease.Create("2160p.BluRay");

            _app.ImportDownload(_movie, hd, ReleaseSourceType.Rss);
            var results = _app.ImportDownload(_movie, uhd, ReleaseSourceType.InteractiveSearch);

            results.Single().Errors.Should().BeEmpty();
            var versions = _app.GetVersions(_movie);
            versions.Should().HaveCount(2);
            versions.Should().OnlyContain(v => v.IsReplaceable);
            versions.Single(v => v.IsMain).RelativePath.Should().Contain("1080p");
            versions.Select(v => File.ReadAllText(_app.PathOf(_movie, v.RelativePath))).Should().BeEquivalentTo(hd.Content, uhd.Content);
        }

        [Test]
        public void should_replace_only_the_file_in_the_same_copy()
        {
            var hd = TestRelease.Create("1080p.WEB-DL");
            var uhd = TestRelease.Create("2160p.BluRay");
            var betterHd = TestRelease.Create("1080p.BluRay");

            _app.ImportDownload(_movie, hd, ReleaseSourceType.Rss);
            _app.ImportDownload(_movie, uhd, ReleaseSourceType.InteractiveSearch);
            var results = _app.ImportDownload(_movie, betterHd, ReleaseSourceType.Rss);

            results.Single().Errors.Should().BeEmpty();
            _app.GetVersions(_movie).Select(v => File.ReadAllText(_app.PathOf(_movie, v.RelativePath))).Should().BeEquivalentTo(betterHd.Content, uhd.Content);
            Directory.GetFiles(_app.RecycleBin, "*.mkv", SearchOption.AllDirectories).Select(File.ReadAllText).Should().BeEquivalentTo(hd.Content);
        }

        [Test]
        public void should_leave_the_folder_of_a_download_with_a_refused_video()
        {
            var better = TestRelease.Create("1080p.BluRay");
            var refused = TestRelease.Create("720p.WEB-DL.Short");
            _app.ImportDownload(_movie, TestRelease.Create("1080p.WEB-DL"), ReleaseSourceType.Rss);

            var path = better.CreateIn(_app.DownloadFolder);
            var refusedPath = refused.WriteTo(Path.Combine(Path.GetDirectoryName(path), refused.Title + ".mkv"));
            var results = _app.ImportExistingDownload(_movie, better, path, _app.Grab(_movie, better, ReleaseSourceType.Rss));

            results.Should().ContainSingle(r => r.Result == ImportResultType.Imported);
            File.ReadAllText(refusedPath).Should().Be(refused.Content);
        }

        [TestCase("Release", "sample", true, false)]
        [TestCase("Release", "Samples/More", true, false)]
        [TestCase("Release", "Sample", false, true)]
        [TestCase("Release", "Extras", true, true)]
        [TestCase("Sample", "Extras", true, true)]
        public void should_delete_the_folder_of_a_download_only_with_samples_in_it(string folderName, string subfolder, bool isShort, bool isKept)
        {
            var other = TestRelease.Create("720p.WEB-DL" + (isShort ? ".Short" : string.Empty));
            var release = TestRelease.Create("1080p.BluRay");
            var folder = Path.Combine(_app.DownloadFolder, folderName);
            var path = release.WriteTo(Path.Combine(folder, release.Title + ".mkv"));
            other.WriteTo(Path.Combine(folder, subfolder, other.Title + ".mkv"));

            _app.ImportExistingDownload(_movie, release, path, _app.Grab(_movie, release, ReleaseSourceType.Rss)).Should().Contain(r => r.Result == ImportResultType.Imported);

            Directory.Exists(folder).Should().Be(isKept);
        }

        [Test]
        public void should_leave_the_folder_of_a_download_with_a_video_that_a_person_did_not_select()
        {
            var selected = TestRelease.Create("1080p.BluRay.Short");
            var other = TestRelease.Create("2160p.WEB-DL.Short");
            var path = selected.CreateIn(_app.DownloadFolder);
            var otherPath = other.WriteTo(Path.Combine(Path.GetDirectoryName(path), other.Title + ".mkv"));

            _app.ManualImportFromDownload(_movie, selected, Path.GetDirectoryName(path), path);

            _app.GetVideosOnDisk(_movie).Should().ContainSingle();
            File.ReadAllText(otherPath).Should().Be(other.Content);
        }

        [Test]
        public void should_leave_the_folder_when_the_second_selected_file_is_in_another_folder()
        {
            var selected = TestRelease.Create("1080p.BluRay.Short");
            var outside = TestRelease.Create("2160p.WEB-DL");
            var other = TestRelease.Create("720p.WEB-DL.Short");
            var path = selected.CreateIn(_app.DownloadFolder);
            var otherPath = other.WriteTo(Path.Combine(Path.GetDirectoryName(path), other.Title + ".mkv"));

            _app.ManualImportFromDownload(_movie, selected, Path.GetDirectoryName(path), path, outside.CreateIn(_app.DownloadFolder));

            File.ReadAllText(otherPath).Should().Be(other.Content);
        }

        [Test]
        public void should_refuse_an_automatic_uhd_download_when_there_is_an_hd_file()
        {
            _app.ImportDownload(_movie, TestRelease.Create("1080p.WEB-DL"), ReleaseSourceType.Rss);

            var results = _app.ImportDownload(_movie, TestRelease.Create("2160p.BluRay"), ReleaseSourceType.Rss);

            results.Single().Result.Should().Be(ImportResultType.Rejected);
            _app.GetVideosOnDisk(_movie).Should().HaveCount(1);
        }

        [Test]
        public void should_refuse_a_picked_release_of_lower_quality()
        {
            _app.ImportDownload(_movie, TestRelease.Create("1080p.BluRay"), ReleaseSourceType.Rss);

            var results = _app.ImportDownload(_movie, TestRelease.Create("720p.WEB-DL"), ReleaseSourceType.InteractiveSearch);

            results.Single().Errors.Single().Should().StartWith("Not an upgrade for existing");
            _app.GetVideosOnDisk(_movie).Should().HaveCount(1);
        }

        [Test]
        public void should_refuse_a_replacement_without_a_recycle_bin()
        {
            _app.ImportDownload(_movie, TestRelease.Create("1080p.WEB-DL"), ReleaseSourceType.Rss);
            Directory.Delete(_app.RecycleBin, true);

            var results = _app.ImportDownload(_movie, TestRelease.Create("1080p.BluRay"), ReleaseSourceType.Rss);

            results.Single().Errors.Single().Should().Contain("no recycle bin");
            _app.GetVideosOnDisk(_movie).Should().HaveCount(1);
            Directory.Exists(_app.RecycleBin).Should().BeFalse();
        }

        [Test]
        public void should_add_a_lower_file_from_a_manual_import_as_kept()
        {
            _app.ImportDownload(_movie, TestRelease.Create("1080p.BluRay"), ReleaseSourceType.Rss);
            var lower = TestRelease.Create("720p.WEB-DL");

            _app.ManualImport(_movie, ImportMode.Copy, lower.CreateIn(_app.DownloadFolder));

            var versions = _app.GetVersions(_movie);
            versions.Should().HaveCount(2);
            versions.Single(v => !v.IsMain).IsReplaceable.Should().BeFalse();
        }

        [Test]
        public void should_not_replace_a_file_of_the_same_manual_import()
        {
            var first = TestRelease.Create("1080p.WEB-DL", "ONE");
            var second = TestRelease.Create("1080p.WEB-DL", "TWO");

            _app.ManualImport(_movie, ImportMode.Copy, first.CreateIn(_app.DownloadFolder), second.CreateIn(_app.DownloadFolder));

            _app.GetVersions(_movie).Should().HaveCount(2);
            _app.GetVersions(_movie).Count(v => v.IsReplaceable).Should().Be(1);
        }

        [Test]
        public void should_add_a_number_to_a_name_that_is_in_use()
        {
            var kept = TestRelease.Create("1080p.WEB-DL");
            var picked = TestRelease.Create("1080p.WEB-DL");
            _app.ManualImport(_movie, ImportMode.Copy, kept.CreateIn(_app.DownloadFolder));
            _app.Get<NzbDrone.Core.Multifile.Storage.IMultifileFileRepository>().DeleteForOwners(new() { _movie.Id });

            _app.ImportDownload(_movie, picked, ReleaseSourceType.InteractiveSearch);

            _app.GetVideosOnDisk(_movie).Should().HaveCount(2);
            _app.GetVideosOnDisk(_movie).Should().Contain(name => name.EndsWith(" [2].mkv"));
            _app.GetVideosOnDisk(_movie).Select(v => File.ReadAllText(_app.PathOf(_movie, v))).Should().BeEquivalentTo(kept.Content, picked.Content);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void should_keep_a_file_that_a_person_moves_to_another_movie(bool wasKept)
        {
            var release = TestRelease.Create("1080p.WEB-DL");
            var otherMovie = AddOtherMovie();
            _app.ImportDownload(otherMovie, release, ReleaseSourceType.Rss);
            var path = _app.GetVersions(otherMovie).Single().RelativePath;
            _app.Editor.SetKeep(otherMovie.Id, path, wasKept);

            _app.ManualImport(_movie, ImportMode.Auto, _app.PathOf(otherMovie, path));

            LibraryState.ReadVideos(_movie.Path).Should().BeEquivalentTo(release.Content);
            _app.GetVersions(_movie).Single().IsReplaceable.Should().BeFalse();

            _app.ImportDownload(_movie, TestRelease.Create("1080p.BluRay"), ReleaseSourceType.Rss).Single().Errors.Should().NotBeEmpty();
            LibraryState.ReadVideos(_movie.Path).Should().BeEquivalentTo(release.Content);
        }

        [Test]
        public void should_not_take_the_file_of_another_movie_through_a_link_to_its_folder()
        {
            var release = TestRelease.Create("1080p.WEB-DL");
            var otherMovie = AddOtherMovie();
            _app.ImportDownload(otherMovie, release, ReleaseSourceType.Rss);
            using var link = new OtherPath(otherMovie.Path, Path.Combine(_app.DownloadFolder, release.Title));
            var path = Path.Combine(link.Path, _app.GetVersions(otherMovie).Single().RelativePath);

            _app.ImportExistingDownload(_movie, release, path, _app.Grab(_movie, release, ReleaseSourceType.InteractiveSearch));

            LibraryState.ReadVideos(otherMovie.Path).Should().BeEquivalentTo(release.Content);
            LibraryState.ReadVideos(_movie.Path).Should().BeEquivalentTo(release.Content);
        }

        private Movie AddOtherMovie()
        {
            return _app.AddMovie(_app.Get<IQualityProfileRepository>().All().First(), "Second Lake");
        }
    }
}
