using System.Collections.Generic;
using System.IO;
using System.Linq;
using FluentAssertions;
using NUnit.Framework;
using NzbDrone.Core.Extras.Metadata;
using NzbDrone.Core.Extras.Metadata.Consumers.Xbmc;
using NzbDrone.Core.Extras.Metadata.Files;
using NzbDrone.Core.Extras.Others;
using NzbDrone.Core.Extras.Subtitles;
using NzbDrone.Core.MediaFiles;
using NzbDrone.Core.MediaFiles.Commands;
using NzbDrone.Core.Messaging.Commands;
using NzbDrone.Core.Movies;
using NzbDrone.Core.Multifile.Files;
using NzbDrone.Core.Multifile.Movies;
using NzbDrone.Core.Organizer;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Test.Common;

namespace NzbDrone.Core.Test.Multifile
{
    [TestFixture]
    [NonParallelizable]
    public class ExtraFilesFixture : TestBase
    {
        private const string SharedName = "Quiet Harbour (2019)";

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
        public void should_import_the_subtitles_of_each_version_under_its_own_name()
        {
            ImportBothWithSubtitles();

            _app.GetVersions(_movie).Should().HaveCount(2);

            foreach (var version in _app.GetVersions(_movie))
            {
                File.Exists(SubtitleOf(version)).Should().BeTrue();
            }

            LinkedSubtitles().Should().Equal(Path.GetFileName(SubtitleOf(Main())));
            _app.Get<ISubtitleFileService>().GetFilesByMovie(_movie.Id).Should().HaveCount(2).And.ContainSingle(f => f.MovieFileId == MovieExtraFiles.NoMainFile);
        }

        [Test]
        public void should_recycle_only_the_subtitles_of_the_replaced_file()
        {
            ImportBothWithSubtitles();
            var main = Main();
            var extra = Extra();
            var oldSubtitle = File.ReadAllText(SubtitleOf(main));
            var otherSubtitle = File.ReadAllText(SubtitleOf(extra));

            ImportWithSubtitle("1080p.BluRay", ReleaseSourceType.Rss);

            File.Exists(SubtitleOf(main)).Should().BeFalse();
            File.ReadAllText(SubtitleOf(extra)).Should().Be(otherSubtitle);
            BinTexts().Should().Contain(oldSubtitle);
            BinTexts().Should().NotContain(otherSubtitle);
            File.Exists(SubtitleOf(Main())).Should().BeTrue();
        }

        [Test]
        public void should_not_overwrite_a_subtitle_of_a_person()
        {
            var release = TestRelease.Create("1080p.BluRay");
            var finalName = "Quiet Harbour (2019) Bluray-1080p-GROUP";
            var own = _app.PathOf(_movie, finalName + ".en.srt");
            Directory.CreateDirectory(_movie.Path);
            File.WriteAllText(own, "written by a person");

            ImportWithSubtitle(release, ReleaseSourceType.InteractiveSearch);

            File.ReadAllText(own).Should().Be("written by a person");
        }

        [Test]
        public void should_correct_wrong_links_and_never_move_the_subtitle_of_another_version()
        {
            ImportBothWithSubtitles();
            var service = _app.Get<ISubtitleFileService>();
            var rows = service.GetFilesByMovie(_movie.Id);
            rows.ForEach(r => r.MovieFileId = Main().OfficialFile.Id);
            service.Upsert(rows);
            var extra = Extra();

            RenameTo("Renamed {Movie Title} {Quality Full}");

            Main().RelativePath.Should().StartWith("Renamed");
            File.Exists(SubtitleOf(Main())).Should().BeTrue();
            Extra().RelativePath.Should().Be(extra.RelativePath);
            File.Exists(SubtitleOf(extra)).Should().BeTrue();
            LibraryState.ShouldBeConsistent(_app, _movie, "after a rename");
        }

        [Test]
        public void should_not_touch_a_subtitle_that_belongs_to_two_videos()
        {
            // Both videos have the same name with another extension.
            var release = TestRelease.Create("1080p.BluRay");
            release.WriteTo(_app.PathOf(_movie, "Copy.mkv"));
            TestRelease.Create("1080p.WEB-DL").WriteTo(_app.PathOf(_movie, "Copy.mp4"));
            var subtitle = _app.PathOf(_movie, "Copy.en.srt");
            File.WriteAllText(subtitle, "for both");
            _app.Scan(_movie);
            _app.GetVersions(_movie).Should().HaveCount(2);

            RenameTo("Renamed {Movie Title} {Quality Full}");
            _app.DeleteMainFile(_movie);

            File.ReadAllText(subtitle).Should().Be("for both");
        }

        [Test]
        public void should_write_the_metadata_of_two_videos_with_the_same_name_only_once()
        {
            CreateVideosWithTheSameName();
            _app.Scan(_movie);
            var nfoPath = _app.PathOf(_movie, SharedName + ".nfo");
            var date = File.GetLastWriteTimeUtc(nfoPath);
            var texts = ReadExtraFiles();
            var rows = CountExtraRows();

            texts[SharedName + ".nfo"].Should().Contain("<movie>");
            rows.Should().Be((1, 1, 1));

            for (var i = 0; i < 3; i++)
            {
                _app.Scan(_movie);

                File.GetLastWriteTimeUtc(nfoPath).Should().Be(date);
                ReadExtraFiles().Should().BeEquivalentTo(texts);
                CountExtraRows().Should().Be(rows);
            }

            _app.Get<IMetadataFileService>().GetFilesByMovie(_movie.Id).Single().MovieFileId.Should().Be(Main().OfficialFile.Id);
        }

        [TestCase("delete main")]
        [TestCase("delete extra")]
        [TestCase("replace main")]
        public void should_leave_the_extra_files_of_two_videos_when_one_is_deleted_or_replaced(string action)
        {
            CreateVideosWithTheSameName();
            _app.Scan(_movie);
            var texts = ReadExtraFiles();

            switch (action)
            {
                case "delete main":
                    _app.DeleteMainFile(_movie);
                    break;
                case "delete extra":
                    _app.Editor.Delete(_movie.Id, Extra());
                    break;
                default:
                    _app.Editor.SetKeep(_movie.Id, Main().RelativePath, false);
                    _app.ImportDownload(_movie, TestRelease.Create("1080p.BluRay"), ReleaseSourceType.Rss).Single().Errors.Should().BeEmpty();
                    break;
            }

            _app.Scan(_movie);
            _app.Scan(_movie);

            Directory.GetFiles(_movie.Path, SharedName + ".*").Count(path => MediaFileExtensions.Extensions.Contains(Path.GetExtension(path))).Should().Be(1);
            ReadExtraFiles().Should().ContainKeys(texts.Keys);

            // We write the metadata again when the other video becomes the main file.
            ReadExtraFiles().Should().Contain(texts.Where(t => !t.Key.EndsWith(".nfo")));
        }

        [Test]
        public void should_leave_subtitles_in_place_when_the_video_is_missing()
        {
            ImportBothWithSubtitles();
            var main = Main();

            File.Delete(_app.PathOf(_movie, main.RelativePath));
            _app.Scan(_movie);
            _app.Scan(_movie);

            File.Exists(SubtitleOf(main)).Should().BeTrue();
        }

        [Test]
        public void should_recycle_the_subtitles_with_a_file_that_a_person_deletes()
        {
            ImportBothWithSubtitles();
            var main = Main();
            var extra = Extra();

            _app.DeleteMainFile(_movie);

            File.Exists(SubtitleOf(main)).Should().BeFalse();
            BinTexts().Should().Contain(t => t.StartsWith("subtitle"));
            File.Exists(SubtitleOf(extra)).Should().BeTrue();
            Main().RelativePath.Should().Be(extra.RelativePath);
        }

        [Test]
        public void should_not_delete_metadata_with_two_rows()
        {
            _app.ImportDownload(_movie, TestRelease.Create("1080p.BluRay"), ReleaseSourceType.Rss);
            var service = _app.Get<IMetadataFileService>();
            var paths = new List<string> { "one.nfo", "two.nfo" };

            foreach (var path in paths)
            {
                File.WriteAllText(_app.PathOf(_movie, path), path);
                service.Upsert(new MetadataFile { MovieId = _movie.Id, MovieFileId = Main().OfficialFile.Id, RelativePath = path, Extension = ".nfo", Consumer = "XbmcMetadata", Type = MetadataType.MovieMetadata });
            }

            _app.Get<MetadataService>().CreateAfterMovieScan(_app.GetMovie(_movie.Id), _app.Get<IMediaFileService>().GetFilesByMovie(_movie.Id));

            paths.Should().OnlyContain(path => File.Exists(_app.PathOf(_movie, path)));
        }

        [Test]
        public void should_not_overwrite_an_existing_backup_of_an_extra_file()
        {
            Directory.CreateDirectory(_movie.Path);
            var path = _app.PathOf(_movie, "movie.nfo");
            File.WriteAllText(path, "newer");
            File.WriteAllText(path + "-orig", "older");
            _app.Get<IOtherExtraFileService>().Upsert(new OtherExtraFile { MovieId = _movie.Id, MovieFileId = MovieExtraFiles.NoMainFile, RelativePath = "movie.nfo", Extension = ".nfo" });

            _app.Get<IOtherExtraFileRenamer>().RenameOtherExtraFile(_app.GetMovie(_movie.Id), path);

            Directory.GetFiles(_movie.Path).Select(File.ReadAllText).Should().BeEquivalentTo("newer", "older");
        }

        [Test]
        public void should_add_a_number_when_a_rename_would_use_the_name_of_another_version()
        {
            _app.ImportDownload(_movie, TestRelease.Create("1080p.WEB-DL"), ReleaseSourceType.Rss);
            _app.ImportDownload(_movie, TestRelease.Create("2160p.WEB-DL"), ReleaseSourceType.InteractiveSearch);
            var contents = LibraryState.ReadVideos(_movie.Path);
            var other = Extra();
            var otherName = Path.GetFileNameWithoutExtension(other.RelativePath);

            RenameTo(otherName);

            Main().RelativePath.Should().Be(otherName + " [2].mkv");
            Extra().RelativePath.Should().Be(other.RelativePath);
            Main().IsReplaceable.Should().BeTrue();
            LibraryState.ReadVideos(_movie.Path).Should().BeEquivalentTo(contents);
            LibraryState.ShouldBeConsistent(_app, _movie, "after a rename to a name in use");
        }

        [Test]
        public void should_show_the_same_name_in_the_preview_as_after_the_rename()
        {
            ImportBothWithSubtitles();
            SetNamingFormat(Path.GetFileNameWithoutExtension(Extra().RelativePath));

            var preview = _app.Get<IRenameMovieFileService>().GetRenamePreviews(new List<int> { _movie.Id }).Single();
            Rename();

            Main().RelativePath.Should().Be(preview.NewPath);
        }

        private void CreateVideosWithTheSameName()
        {
            _app.Get<IMetadataFactory>().Create(new MetadataDefinition
            {
                Enable = true,
                Name = "Kodi",
                Implementation = nameof(XbmcMetadata),
                ConfigContract = nameof(XbmcMetadataSettings),
                Settings = new XbmcMetadataSettings { MovieImages = false }
            });

            TestRelease.Create("1080p.WEB-DL").WriteTo(_app.PathOf(_movie, SharedName + ".mkv"));
            TestRelease.Create("720p.WEB-DL").WriteTo(_app.PathOf(_movie, SharedName + ".avi"));
            File.WriteAllText(_app.PathOf(_movie, SharedName + ".en.srt"), "subtitle");
            File.WriteAllText(_app.PathOf(_movie, SharedName + ".pdf"), "notes");
        }

        private Dictionary<string, string> ReadExtraFiles()
        {
            return Directory.GetFiles(_movie.Path)
                .Where(path => !MediaFileExtensions.Extensions.Contains(Path.GetExtension(path)))
                .ToDictionary(Path.GetFileName, File.ReadAllText);
        }

        private (int Metadata, int Subtitles, int Others) CountExtraRows()
        {
            return (_app.Get<IMetadataFileService>().GetFilesByMovie(_movie.Id).Count,
                    _app.Get<ISubtitleFileService>().GetFilesByMovie(_movie.Id).Count,
                    _app.Get<IOtherExtraFileService>().GetFilesByMovie(_movie.Id).Count);
        }

        private void RenameTo(string format)
        {
            SetNamingFormat(format);
            Rename();
        }

        private void SetNamingFormat(string format)
        {
            var naming = _app.Get<INamingConfigService>().GetConfig();
            naming.StandardMovieFormat = format;
            _app.Get<INamingConfigService>().Save(naming);
        }

        private void Rename()
        {
            _app.Get<IExecute<RenameMovieCommand>>().Execute(new RenameMovieCommand { MovieIds = new List<int> { _movie.Id } });
        }

        private void ImportBothWithSubtitles()
        {
            ImportWithSubtitle("1080p.WEB-DL", ReleaseSourceType.Rss);
            ImportWithSubtitle("2160p.WEB-DL", ReleaseSourceType.InteractiveSearch);
        }

        private void ImportWithSubtitle(string quality, ReleaseSourceType source)
        {
            ImportWithSubtitle(TestRelease.Create(quality), source);
        }

        private void ImportWithSubtitle(TestRelease release, ReleaseSourceType source)
        {
            var path = release.CreateIn(_app.DownloadFolder);

            File.WriteAllText(Path.ChangeExtension(path, ".en.srt"), "subtitle of " + release.Content);
            _app.ImportExistingDownload(_movie, release, path, _app.Grab(_movie, release, source)).Single().Errors.Should().BeEmpty();
        }

        private MovieVersion Main() => _app.GetVersions(_movie).Single(v => v.IsMain);

        private MovieVersion Extra() => _app.GetVersions(_movie).Single(v => !v.IsMain);

        private string SubtitleOf(MovieVersion version)
        {
            return _app.PathOf(_movie, RelativePaths.WithoutExtension(version.RelativePath) + ".en.srt");
        }

        private List<string> LinkedSubtitles()
        {
            var movieFileId = _app.GetMovie(_movie.Id).MovieFileId;

            return _app.Get<ISubtitleFileService>().GetFilesByMovie(_movie.Id).Where(f => f.MovieFileId == movieFileId).Select(f => f.RelativePath).ToList();
        }

        private List<string> BinTexts()
        {
            return Directory.GetFiles(_app.RecycleBin, "*", SearchOption.AllDirectories).Select(File.ReadAllText).ToList();
        }
    }
}
