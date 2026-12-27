using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using NUnit.Framework;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.MediaFiles;
using NzbDrone.Core.Movies;
using NzbDrone.Core.Multifile;
using NzbDrone.Core.Multifile.Files;
using NzbDrone.Core.Multifile.Movies;
using NzbDrone.Core.Multifile.Storage;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Profiles.Qualities;
using NzbDrone.Core.Qualities;
using NzbDrone.Test.Common;

namespace NzbDrone.Core.Test.Multifile
{
    [TestFixture]
    [NonParallelizable]
    public class EditorFixture : TestBase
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
        public void should_store_keep_for_a_file_that_is_missing_at_the_moment()
        {
            _app.ImportDownload(_movie, TestRelease.Create("1080p.WEB-DL"), ReleaseSourceType.Rss);
            _app.ImportDownload(_movie, TestRelease.Create("2160p.WEB-DL"), ReleaseSourceType.InteractiveSearch);
            var relativePath = _app.GetVersions(_movie).Single(v => !v.IsMain).RelativePath;
            var path = _app.PathOf(_movie, relativePath);
            File.Move(path, path + ".away");

            _app.Editor.SetKeep(_movie.Id, relativePath, true);
            File.Move(path + ".away", path);

            _app.GetVersions(_movie).Single(v => v.RelativePath == relativePath).IsReplaceable.Should().BeFalse();
        }

        [TestCase("1080p")]
        [TestCase("2160p")]
        public void should_add_a_picked_release_next_to_a_file_that_a_person_keeps(string resolution)
        {
            ImportBoth();
            var kept = PathOf(resolution + ".WEB-DL");
            var content = File.ReadAllText(_app.PathOf(_movie, kept));

            _app.Editor.SetKeep(_movie.Id, kept, true);
            _app.ImportDownload(_movie, TestRelease.Create(resolution + ".BluRay"), ReleaseSourceType.InteractiveSearch).Single().Errors.Should().BeEmpty();

            File.ReadAllText(_app.PathOf(_movie, kept)).Should().Be(content);
            _app.GetVersions(_movie).Should().HaveCount(3);
            LibraryState.ShouldBeConsistent(_app, _movie, "after Keep and a pick");
        }

        [Test]
        public void should_not_allow_two_replaceable_files_in_one_copy()
        {
            _app.ImportDownload(_movie, TestRelease.Create("1080p.WEB-DL"), ReleaseSourceType.Rss);
            var kept = PathOf("1080p.WEB-DL");
            _app.Editor.SetKeep(_movie.Id, kept, true);
            _app.ImportDownload(_movie, TestRelease.Create("1080p.BluRay"), ReleaseSourceType.InteractiveSearch);

            Assert.Throws<MultifileConflictException>(() => _app.Editor.SetKeep(_movie.Id, kept, false));

            _app.Editor.SetKeep(_movie.Id, PathOf("1080p.BluRay"), true);
            _app.Editor.SetKeep(_movie.Id, kept, false);
            _app.GetVersions(_movie).Single(v => v.IsReplaceable).RelativePath.Should().Be(kept);
        }

        [Test]
        public void should_refuse_a_place_that_already_has_a_replaceable_file()
        {
            ImportBoth();

            Assert.Throws<MultifileConflictException>(() => _app.Editor.SetCopy(_movie.Id, PathOf("2160p"), HdCopy));

            LibraryState.ShouldBeConsistent(_app, _movie, "after a refused change");
        }

        [Test]
        public void should_use_the_place_that_a_person_set()
        {
            ImportBoth();
            var uhd = PathOf("2160p");
            _app.Editor.SetKeep(_movie.Id, uhd, true);

            _app.Editor.SetCopy(_movie.Id, uhd, HdCopy);

            Version("2160p").CopyId.Should().Be(HdCopy);
            Version("2160p").IsReplaceable.Should().BeFalse();
            _app.Scan(_movie);
            Version("2160p").CopyId.Should().Be(HdCopy);
            Assert.Throws<MultifileConflictException>(() => _app.Editor.SetKeep(_movie.Id, uhd, false));

            _app.Editor.SetCopy(_movie.Id, uhd, null);
            Version("2160p").CopyId.Should().Be(UhdCopy);
            Version("2160p").IsReplaceable.Should().BeFalse();
        }

        [Test]
        public void should_remember_the_place_of_a_kept_main_file()
        {
            _app.ImportDownload(_movie, TestRelease.Create("1080p.WEB-DL"), ReleaseSourceType.Rss);
            var path = PathOf("1080p");
            _app.Editor.SetKeep(_movie.Id, path, true);

            _app.Editor.SetCopy(_movie.Id, path, UhdCopy);
            _app.Scan(_movie);

            _app.GetVersions(_movie).Single().CopyId.Should().Be(UhdCopy);
            _app.GetVersions(_movie).Single().IsReplaceable.Should().BeFalse();
        }

        [Test]
        public void should_keep_a_file_with_an_unknown_place_until_a_person_sets_it()
        {
            var unreadable = TestRelease.CreateUnreadable("DVDRip");
            unreadable.WriteTo(_app.PathOf(_movie, unreadable.Title + ".mkv"));
            _app.Scan(_movie);
            var path = PathOf("");

            _app.GetVersions(_movie).Single().CopyId.Should().BeNull();
            Assert.Throws<MultifileConflictException>(() => _app.Editor.SetKeep(_movie.Id, path, false));
            _app.Editor.SetCopy(_movie.Id, path, HdCopy);
            _app.Editor.SetKeep(_movie.Id, path, false);

            _app.GetVersions(_movie).Single().IsReplaceable.Should().BeTrue();
            Assert.Throws<MultifileConflictException>(() => _app.Editor.SetCopy(_movie.Id, path, null));
        }

        [Test]
        public void should_not_end_keep_for_a_file_that_changed_after_the_request()
        {
            _app.ImportDownload(_movie, TestRelease.Create("1080p.WEB-DL"), ReleaseSourceType.Rss);
            var version = _app.GetVersions(_movie).Single();
            File.WriteAllText(_app.PathOf(_movie, version.RelativePath), TestRelease.Create("1080p.HDTV", "OTHERGROUP").Content);
            _app.Scan(_movie);

            Assert.Throws<MultifileConflictException>(() => _app.Editor.SetKeep(_movie.Id, version.RelativePath, false, version.Size));

            _app.GetVersions(_movie).Single().IsReplaceable.Should().BeFalse();
        }

        [Test]
        public void should_delete_only_the_chosen_extra_version()
        {
            ImportBoth();
            var uhd = Version("2160p");

            _app.Editor.Delete(_movie.Id, uhd);

            _app.GetVideosOnDisk(_movie).Should().Equal(PathOf("1080p"));
            LibraryState.ReadVideos(_app.RecycleBin).Should().HaveCount(1);
            Assert.Throws<MultifileConflictException>(() => _app.Editor.Delete(_movie.Id, Version("1080p")));
            LibraryState.ShouldBeConsistent(_app, _movie, "after a delete");
        }

        [TestCase("other content")]
        [TestCase("replaced")]
        [TestCase("other folder")]
        public void should_not_delete_a_main_file_that_changed_after_the_request(string change)
        {
            _app.ImportDownload(_movie, TestRelease.Create("1080p.WEB-DL"), ReleaseSourceType.Rss);
            var movie = _app.GetMovie(_movie.Id);
            var file = _app.Get<IMediaFileService>().GetMovie(movie.MovieFileId);

            switch (change)
            {
                case "other content":
                    File.AppendAllText(_app.PathOf(_movie, file.RelativePath), "changed");
                    break;
                case "replaced":
                    _app.SetNaming(MultifileTestApp.NamingFormats[1]);
                    _app.Rename(_movie);
                    file = _app.Get<IMediaFileService>().GetMovie(movie.MovieFileId);
                    _app.ImportDownload(_movie, TestRelease.Create("1080p.BluRay"), ReleaseSourceType.Rss).Single().Errors.Should().BeEmpty();
                    break;
                case "other folder":
                    var newPath = _movie.Path + " moved";
                    Directory.Move(_movie.Path, newPath);
                    Directory.CreateDirectory(_movie.Path);
                    File.Copy(Path.Combine(newPath, file.RelativePath), _app.PathOf(_movie, file.RelativePath));
                    movie.Path = newPath;
                    _app.Get<IMovieService>().UpdatePath(movie);
                    movie = _app.GetMovie(_movie.Id);
                    movie.Path = _movie.Path;
                    break;
            }

            var library = LibraryState.ReadVideos(_app.LibraryFolder);

            Assert.Throws<MultifileConflictException>(() => _app.Get<IDeleteMediaFiles>().DeleteMovieFile(movie, file));

            LibraryState.ReadVideos(_app.LibraryFolder).Should().BeEquivalentTo(library);
        }

        [Test]
        public void should_not_delete_a_file_of_another_movie()
        {
            _app.ImportDownload(_movie, TestRelease.Create("1080p.WEB-DL"), ReleaseSourceType.Rss);
            var otherMovie = _app.AddMovie(_app.Get<IQualityProfileService>().All().Last(), "Second Lake");
            var file = _app.Get<IMediaFileService>().GetMovie(_app.GetMovie(_movie.Id).MovieFileId);
            TestRelease.Create("1080p.HDTV").WriteTo(_app.PathOf(otherMovie, file.RelativePath));

            Assert.Throws<MultifileConflictException>(() => _app.Get<IDeleteMediaFiles>().DeleteMovieFile(otherMovie, file));

            LibraryState.ReadVideos(_app.LibraryFolder).Should().HaveCount(2);
            _app.GetVersions(_movie).Should().ContainSingle();
        }

        [Test]
        public void should_not_delete_an_extra_version_that_was_replaced_after_the_request()
        {
            _app.SetNaming(MultifileTestApp.NamingFormats[2]);
            ImportBoth();
            var chosen = Version("2160p");
            var other = TestRelease.Create("2160p.WEB-DL", "OTHERGROUP");
            other.WriteTo(_app.PathOf(_movie, chosen.RelativePath));
            _app.Scan(_movie);

            Assert.Throws<MultifileConflictException>(() => _app.Editor.Delete(_movie.Id, chosen));

            LibraryState.ReadVideos(_movie.Path).Should().HaveCount(2).And.Contain(other.Content);
        }

        [Test]
        public void should_keep_every_file()
        {
            ImportBoth();
            var id = _app.Get<IDatabaseIdentity>().CurrentId;

            _app.Editor.KeepAll().Should().Be(2);

            _app.GetVersions(_movie).Should().OnlyContain(v => !v.IsReplaceable);
            _app.Get<IDatabaseIdentity>().CurrentId.Should().NotBe(id);
        }

        [Test]
        public void should_prepare_the_settings_for_the_official_build()
        {
            ImportBoth();
            var config = _app.Get<IConfigService>();
            config.ListSyncLevel = "removeAndDelete";
            config.DownloadPropersAndRepacks = ProperDownloadTypes.PreferAndUpgrade;

            var result = _app.Get<IPrepareForOfficialService>().Prepare();

            result.Changes.Should().HaveCount(3);
            result.ExtraFiles.Should().Equal(_app.PathOf(_movie, PathOf("2160p")));
            config.ListSyncLevel.Should().Be("removeAndKeep");
            config.DownloadPropersAndRepacks.Should().Be(ProperDownloadTypes.DoNotPrefer);
            _app.Get<IQualityProfileService>().All().Should().OnlyContain(p => !p.UpgradeAllowed);
        }

        [Test]
        public void should_refuse_to_prepare_without_a_recycle_bin()
        {
            _app.Get<IConfigService>().RecycleBin = "";

            Assert.Throws<MultifileConflictException>(() => _app.Get<IPrepareForOfficialService>().Prepare());

            _app.Get<IQualityProfileService>().All().Should().OnlyContain(p => p.UpgradeAllowed);
        }

        [Test]
        public void should_refuse_a_change_while_another_thread_works_on_the_movie()
        {
            ImportBoth();
            using var isLocked = new ManualResetEventSlim();
            using var canRelease = new ManualResetEventSlim();

            var other = Task.Run(() =>
            {
                using (_app.Get<IOwnerLocks>().Enter(_movie.Id))
                {
                    isLocked.Set();
                    canRelease.Wait(TimeSpan.FromMinutes(1));
                }
            });

            isLocked.Wait();
            Assert.Throws<MultifileConflictException>(() => _app.Editor.SetKeep(_movie.Id, PathOf("1080p"), true));
            canRelease.Set();
            other.Wait();
            _app.Editor.SetKeep(_movie.Id, PathOf("1080p"), true);
            Version("1080p").IsReplaceable.Should().BeFalse();
        }

        [Test]
        public void should_not_replace_a_file_that_a_person_keeps_during_the_copy()
        {
            _app.ImportDownload(_movie, TestRelease.Create("1080p.WEB-DL"), ReleaseSourceType.Rss);

            for (var i = 0; i < 10; i++)
            {
                var better = TestRelease.Create("1080p.BluRay", "GROUP" + i);
                var before = _app.GetVersions(_movie).Single(v => v.IsReplaceable);
                var content = File.ReadAllText(_app.PathOf(_movie, before.RelativePath));
                var wasKept = false;

                var tasks = new[]
                {
                    Task.Run(() => _app.ImportDownload(_movie, better, ReleaseSourceType.InteractiveSearch)),
                    Task.Run(() => _app.Scan(_movie)),
                    Task.Run(() =>
                    {
                        try
                        {
                            _app.Editor.SetKeep(_movie.Id, before.RelativePath, true);
                            wasKept = true;
                        }
                        catch (MultifileConflictException)
                        {
                            // The import was first, so the file is in the recycle bin.
                        }
                    })
                };

                Task.WaitAll(tasks);

                if (wasKept)
                {
                    LibraryState.ReadVideos(_movie.Path).Should().Contain(content);
                }
                else
                {
                    LibraryState.ReadVideos(_movie.Path).Concat(LibraryState.ReadVideos(_app.RecycleBin)).Should().Contain(content);
                }

                LibraryState.ShouldBeConsistent(_app, _movie, $"after round {i}");
            }
        }

        private void ImportBoth()
        {
            _app.ImportDownload(_movie, TestRelease.Create("1080p.WEB-DL"), ReleaseSourceType.Rss).Single().Errors.Should().BeEmpty();
            _app.ImportDownload(_movie, TestRelease.Create("2160p.WEB-DL"), ReleaseSourceType.InteractiveSearch).Single().Errors.Should().BeEmpty();
        }

        private MovieVersion Version(string name)
        {
            var words = name.Split('.');

            return _app.GetVersions(_movie).Single(v => words.All(w => v.RelativePath.Contains(w.Replace("WEB-DL", "WEB").Replace("BluRay", "Bluray"))));
        }

        private string PathOf(string name)
        {
            return Version(name).RelativePath;
        }
    }
}
