using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using FluentAssertions;
using NUnit.Framework;
using NzbDrone.Core.MediaFiles;
using NzbDrone.Core.MediaFiles.MovieImport;
using NzbDrone.Core.Movies;
using NzbDrone.Core.Multifile.Files;
using NzbDrone.Core.Multifile.Storage;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Profiles.Qualities;
using NzbDrone.Core.RootFolders;
using NzbDrone.Test.Common;

namespace NzbDrone.Core.Test.Multifile
{
    [TestFixture]
    [NonParallelizable]
    public class ScanFixture : TestBase
    {
        private const int UhdCopy = 1;
        private const int HdCopy = 2;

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
        public void should_not_change_known_files()
        {
            ImportBoth();
            var before = _app.GetVersions(_movie).Select(v => (v.RelativePath, v.IsMain, v.IsReplaceable, v.CopyId)).ToList();

            _app.Scan(_movie);
            _app.Scan(_movie);

            _app.GetVersions(_movie).Select(v => (v.RelativePath, v.IsMain, v.IsReplaceable, v.CopyId)).Should().BeEquivalentTo(before);
            LibraryState.ShouldBeConsistent(_app, _movie, "after two scans");
        }

        [TestCase("Other")]
        [TestCase("SCENE")]
        public void should_not_forget_files_with_the_name_of_an_extra(string group)
        {
            foreach (var quality in new[] { "1080p.BluRay", "2160p.BluRay" })
            {
                _app.ManualImport(_movie, ImportMode.Move, TestRelease.Create(quality, group).CreateIn(_app.DownloadFolder));
            }

            var before = _app.GetVersions(_movie).Select(v => (v.RelativePath, v.IsMain, v.IsReplaceable)).ToList();
            before.Should().HaveCount(2);

            _app.Scan(_movie);

            _app.GetVersions(_movie).Select(v => (v.RelativePath, v.IsMain, v.IsReplaceable)).Should().BeEquivalentTo(before);
            LibraryState.ShouldBeConsistent(_app, _movie, "after a scan");
        }

        [TestCase(true)]
        [TestCase(false)]
        public void should_keep_a_file_with_the_name_of_an_extra_when_it_returns(bool isSameSize)
        {
            _app.ManualImport(_movie, ImportMode.Move, TestRelease.Create("1080p.BluRay", "OTHER").CreateIn(_app.DownloadFolder));
            var path = _app.PathOf(_movie, _app.GetVersions(_movie).Single().RelativePath);
            var content = File.ReadAllText(path) + (isSameSize ? string.Empty : "+");
            File.Delete(path);
            _app.Scan(_movie);
            _app.GetVersions(_movie).Should().BeEmpty();

            File.WriteAllText(path, content);
            _app.Scan(_movie);
            _app.Scan(_movie);

            _app.GetVersions(_movie).Single().IsReplaceable.Should().BeFalse();
            LibraryState.ShouldBeConsistent(_app, _movie, "after the file returned");
        }

        [Test]
        public void should_keep_a_file_of_the_same_size_with_another_picture()
        {
            var (hdPath, uhdPath) = ImportBoth();
            var content = File.ReadAllText(hdPath);
            var size = new FileInfo(uhdPath).Length;
            File.WriteAllText(uhdPath, content.PadRight((int)size, '+')[..(int)size]);

            _app.ManualImport(_movie, ImportMode.Auto, uhdPath);

            _app.GetVersions(_movie).Should().HaveCount(2).And.ContainSingle(v => !v.IsReplaceable).Which.RelativePath.Should().Be(Path.GetFileName(uhdPath));
        }

        /// <summary>The message for a library without known files contains this way out.</summary>
        [Test]
        public void should_keep_every_renamed_file_after_every_movie_is_removed_and_added_again()
        {
            var profile = _app.Get<IQualityProfileRepository>().All().First();
            var other = _app.AddMovie(profile, "Second Lake");
            ImportBoth();
            _app.ImportDownload(other, TestRelease.Create("1080p.WEB-DL"), ReleaseSourceType.Rss).Single().Errors.Should().BeEmpty();

            foreach (var path in Directory.GetFiles(_app.LibraryFolder, "*.mkv", SearchOption.AllDirectories))
            {
                File.Move(path, Path.Combine(Path.GetDirectoryName(path), $"renamed {Path.GetFileName(path)}"));
            }

            var before = ReadLibrary();
            _app.Scan(_movie);
            _app.GetVersions(_movie).Should().OnlyContain(v => !v.RelativePath.StartsWith("renamed"));

            _app.RemoveOwner(_movie, false);
            _app.RemoveOwner(other, false);
            _app.Get<IRootFolderService>().AllWithUnmappedFolders().SelectMany(r => r.UnmappedFolders).Select(f => f.Path)
                .Should().BeEquivalentTo(new[] { _movie.Path, other.Path }, "Library Import finds the folders of the removed movies");
            var movies = new[] { _app.AddMovie(profile), _app.AddMovie(profile, "Second Lake") };
            movies.ToList().ForEach(_app.Scan);

            ReadLibrary().Should().BeEquivalentTo(before).And.HaveCount(3);
            movies.SelectMany(m => _app.GetVersions(m).Select(v => _app.PathOf(m, v.RelativePath))).Should().BeEquivalentTo(before.Keys);
            movies.SelectMany(_app.GetVersions).Should().OnlyContain(v => !v.IsReplaceable);
            ExceptionVerification.IgnoreWarns();
        }

        [Test]
        public void should_change_no_entry_when_a_folder_cannot_be_read()
        {
            ImportBoth();
            var before = _app.GetVersions(_movie).Select(v => (v.RelativePath, v.IsMain, v.IsReplaceable)).ToList();
            var folder = Directory.CreateDirectory(_app.PathOf(_movie, "Closed")).FullName;
            File.Delete(_app.PathOf(_movie, before[0].RelativePath));
            File.SetUnixFileMode(folder, UnixFileMode.None);

            try
            {
                _app.Scan(_movie);
            }
            finally
            {
                File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }

            _app.GetVersions(_movie).Select(v => (v.RelativePath, v.IsMain, v.IsReplaceable)).Should().BeEquivalentTo(before.Select((v, i) => (v.RelativePath, v.IsMain, i != 0 && v.IsReplaceable)));
            ExceptionVerification.IgnoreWarns();
        }

        [Test]
        public void should_find_a_file_in_a_folder_that_is_created_while_the_scan_waits()
        {
            var otherMovie = _app.AddMovie(_app.Get<IQualityProfileRepository>().All().First(), "Second Lake");
            TestRelease.Create("1080p.HDTV").WriteTo(_app.PathOf(otherMovie, "Other.mkv"));
            var movie = _app.GetMovie(_movie.Id);

            if (Directory.Exists(movie.Path))
            {
                Directory.Delete(movie.Path, true);
            }

            var scan = new Thread(() => _app.Get<IDiskScanService>().Scan(movie));

            using (_app.Get<IOwnerLocks>().Enter(movie.Id))
            {
                scan.Start();

                // The scan has nothing to do before the lock that takes this long.
                scan.Join(TimeSpan.FromSeconds(1)).Should().BeFalse();
                TestRelease.Create("1080p.BluRay").WriteTo(_app.PathOf(movie, "Film.mkv"));
            }

            scan.Join();

            _app.GetVersions(movie).Should().ContainSingle();
        }

        /// <summary>This can fail only when the second disk ignores upper and lower case.</summary>
        [Test]
        public void should_have_one_entry_after_a_rename_of_only_upper_and_lower_case()
        {
            using var disk = new SecondDisk();
            using var app = new MultifileTestApp(disk.Folder);
            var movie = app.AddMovie(app.Configure());
            var release = TestRelease.Create("1080p.WEB-DL");
            app.ImportDownload(movie, release, ReleaseSourceType.Rss);
            var path = app.PathOf(movie, app.GetVersions(movie).Single().RelativePath);

            // On a disk that ignores case, a direct rename can do nothing.
            File.Move(path, path + ".tmp");
            File.Move(path + ".tmp", Path.Combine(movie.Path, Path.GetFileName(path).ToLowerInvariant()));
            app.Scan(movie);

            app.GetVersions(movie).Single().IsReplaceable.Should().BeFalse();
            app.ImportDownload(movie, TestRelease.Create("1080p.BluRay"), ReleaseSourceType.Rss).Single().Errors.Should().NotBeEmpty();
            LibraryState.ReadVideos(movie.Path).Should().BeEquivalentTo(release.Content);
        }

        [Test]
        public void should_make_the_extra_version_the_main_file_when_the_main_file_is_missing()
        {
            var (hdPath, uhdPath) = ImportBoth();

            File.Move(hdPath, Path.Combine(TempFolder, "away.mkv"));
            _app.Scan(_movie);

            var version = _app.GetVersions(_movie).Single();
            _app.PathOf(_movie, version.RelativePath).Should().Be(uhdPath);
            version.IsMain.Should().BeTrue();
            version.IsReplaceable.Should().BeTrue();
            LibraryState.ShouldBeConsistent(_app, _movie, "after the main file disappeared");
        }

        [Test]
        public void should_refuse_automatic_grabs_until_a_missing_file_is_back()
        {
            var release = TestRelease.Create("1080p.WEB-DL");
            _app.ImportDownload(_movie, release, ReleaseSourceType.Rss);
            var path = _app.PathOf(_movie, _app.GetVersions(_movie).Single().RelativePath);
            var away = Path.Combine(TempFolder, "away.mkv");

            File.Move(path, away);
            _app.Scan(_movie);
            _app.GetRejections(TestRelease.Create("1080p.BluRay")).Should().Contain(r => r.Contains("disappeared"));
            _app.GetRejections(TestRelease.Create("1080p.BluRay"), true).Should().BeEmpty();

            File.Move(away, path);
            _app.Scan(_movie);
            _app.GetRejections(TestRelease.Create("1080p.BluRay")).Should().Contain(r => !r.Contains("disappeared"), "the returned file is kept");
            _app.Get<IMultifileStateRepository>().GetVanishedFiles(_movie.Id).Should().BeEmpty();
            _app.GetVersions(_movie).Single().IsReplaceable.Should().BeFalse();
        }

        [Test]
        public void should_not_note_missing_files_when_the_library_disk_is_missing()
        {
            ImportBoth();
            var hidden = _app.LibraryFolder + "-hidden";

            Directory.Move(_app.LibraryFolder, hidden);
            _app.Scan(_movie);
            Directory.CreateDirectory(_app.LibraryFolder);
            _app.Scan(_movie);
            Directory.Delete(_app.LibraryFolder);
            Directory.Move(hidden, _app.LibraryFolder);

            _app.GetVersions(_movie).Should().HaveCount(2);
            _app.GetVersions(_movie).Should().OnlyContain(v => v.IsReplaceable);
            _app.Get<IMultifileStateRepository>().GetVanishedFiles(_movie.Id).Should().BeEmpty();
        }

        [Test]
        public void should_keep_a_file_that_another_program_changed()
        {
            var (hdPath, uhdPath) = ImportBoth();

            File.AppendAllText(hdPath, " changed by a person");
            File.AppendAllText(uhdPath, " changed by a person");
            _app.Scan(_movie);

            _app.GetVersions(_movie).Should().HaveCount(2);
            _app.GetVersions(_movie).Should().OnlyContain(v => !v.IsReplaceable);
        }

        [Test]
        public void should_keep_a_new_file_that_a_person_put_in_the_folder()
        {
            ImportBoth();
            var own = TestRelease.Create("1080p.BluRay", "OWN");

            own.WriteTo(_app.PathOf(_movie, own.Title + ".mkv"));
            _app.Scan(_movie);

            var version = _app.GetVersions(_movie).Single(v => v.RelativePath.Contains("OWN"));
            version.IsMain.Should().BeFalse();
            version.IsReplaceable.Should().BeFalse();
            version.CopyId.Should().Be(HdCopy);
            LibraryState.ShouldBeConsistent(_app, _movie, "after a scan with a new file");
        }

        [Test]
        public void should_make_a_deleted_main_file_an_extra_version_again_only_when_it_returns()
        {
            var (hdPath, uhdPath) = ImportBoth();
            var content = File.ReadAllText(uhdPath);

            _app.DeleteMainFile(_movie);

            File.Exists(hdPath).Should().BeFalse();
            File.ReadAllText(uhdPath).Should().Be(content);
            _app.GetVersions(_movie).Single().IsMain.Should().BeTrue();
            LibraryState.ShouldBeConsistent(_app, _movie, "after a person deleted the main file");
            _app.Get<IMultifileStateRepository>().GetVanishedFiles(_movie.Id).Should().BeEmpty();
        }

        [TestCase("1080p.BluRay")]
        [TestCase("2160p.BluRay")]
        public void should_recognise_a_file_with_a_number_after_its_row_is_removed(string quality)
        {
            var first = TestRelease.Create(quality, "FIRST");
            var second = TestRelease.Create(quality, "FIRST");
            _app.ImportDownload(_movie, first, ReleaseSourceType.InteractiveSearch);
            _app.Editor.SetKeep(_movie.Id, _app.GetVersions(_movie).Single().RelativePath, true);
            _app.ImportDownload(_movie, second, ReleaseSourceType.InteractiveSearch);
            var numbered = _app.GetVersions(_movie).Single(v => v.RelativePath.Contains("[2]"));

            _app.Get<IMultifileFileRepository>().Purge();
            _app.Scan(_movie);

            var found = _app.GetVersions(_movie).Single(v => RelativePaths.AreSame(v.RelativePath, numbered.RelativePath));
            found.IsReplaceable.Should().BeFalse();
            found.StoredFile.Quality.Quality.Should().Be(numbered.StoredFile.Quality.Quality);
            found.StoredFile.ReleaseGroup.Should().Be("FIRST");
        }

        private Dictionary<string, string> ReadLibrary()
        {
            return Directory.GetFiles(_app.LibraryFolder, "*.mkv", SearchOption.AllDirectories).ToDictionary(path => path, File.ReadAllText);
        }

        private (string HdPath, string UhdPath) ImportBoth()
        {
            _app.ImportDownload(_movie, TestRelease.Create("1080p.WEB-DL"), ReleaseSourceType.Rss).Single().Errors.Should().BeEmpty();
            _app.ImportDownload(_movie, TestRelease.Create("2160p.WEB-DL"), ReleaseSourceType.InteractiveSearch).Single().Errors.Should().BeEmpty();

            var versions = _app.GetVersions(_movie);

            return (_app.PathOf(_movie, versions.Single(v => v.CopyId == HdCopy).RelativePath),
                    _app.PathOf(_movie, versions.Single(v => v.CopyId == UhdCopy).RelativePath));
        }
    }
}
