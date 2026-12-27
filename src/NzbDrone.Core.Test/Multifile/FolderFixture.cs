using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using FluentAssertions;
using NUnit.Framework;
using NzbDrone.Common.Disk;
using NzbDrone.Core.AutoTagging;
using NzbDrone.Core.AutoTagging.Specifications;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.MediaFiles;
using NzbDrone.Core.Messaging.Commands;
using NzbDrone.Core.Movies;
using NzbDrone.Core.Movies.Commands;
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
    public class FolderFixture : TestBase
    {
        private MultifileTestApp _app;
        private Movie _movie;
        private string _newPath;
        private FaultInjector _faults;
        private SecondDisk _otherDisk;

        [SetUp]
        public void SetUp()
        {
            _otherDisk = null;
            _faults = new FaultInjector();
            _app = new MultifileTestApp(TempFolder, _faults);
            _movie = _app.AddMovie(_app.Configure());
            _app.ImportDownload(_movie, TestRelease.Create("1080p.WEB-DL"), ReleaseSourceType.Rss);
            _app.ImportDownload(_movie, TestRelease.Create("2160p.WEB-DL"), ReleaseSourceType.InteractiveSearch);
            _newPath = Path.Combine(_app.LibraryFolder, "Another folder");
        }

        [TearDown]
        public void TearDown()
        {
            _app.Dispose();
            _otherDisk?.Dispose();
        }

        [Test]
        public void should_move_every_version_with_the_folder()
        {
            var contents = LibraryState.ReadVideos(_movie.Path);

            Move();

            var moved = _app.GetMovie(_movie.Id);
            moved.Path.Should().Be(_newPath);
            LibraryState.ReadVideos(_newPath).Should().BeEquivalentTo(contents);
            LibraryState.ShouldBeConsistent(_app, moved, "after a move");
            _app.GetVersions(_movie).Should().OnlyContain(v => v.IsReplaceable);
        }

        [Test]
        public void should_move_every_file_to_another_disk()
        {
            var contents = LibraryState.ReadVideos(_movie.Path);
            var subtitle = Path.Combine(_movie.Path, "Subs", "English.srt");
            Directory.CreateDirectory(Path.GetDirectoryName(subtitle));
            File.WriteAllText(subtitle, "subtitle");
            var date = File.GetLastWriteTimeUtc(subtitle);
            UseOtherDisk();

            Move();

            Directory.Exists(_movie.Path).Should().BeFalse();
            _app.GetMovie(_movie.Id).Path.Should().Be(_newPath);
            LibraryState.ReadVideos(_newPath).Should().BeEquivalentTo(contents);
            File.GetLastWriteTimeUtc(Path.Combine(_newPath, "Subs", "English.srt")).Should().BeCloseTo(date, TimeSpan.FromMilliseconds(10));
            Directory.GetFileSystemEntries(_otherDisk.Folder).Should().ContainSingle();
            LibraryState.ShouldBeConsistent(_app, _app.GetMovie(_movie.Id), "after a move");
        }

        [TestCase(false)]
        [TestCase(true)]
        public void should_keep_files_that_another_program_adds_or_changes_during_the_move(bool isDestinationPresent)
        {
            var added = TestRelease.Create("1080p.HDTV", "ADDED");
            var changed = TestRelease.Create("1080p.HDTV", "CHANGED");
            var contents = LibraryState.ReadVideos(_movie.Path);
            var changedPath = _app.PathOf(_movie, _app.GetVersions(_movie).First().RelativePath);
            UseOtherDisk();

            if (isDestinationPresent)
            {
                Directory.CreateDirectory(_newPath);
            }

            _faults.RunBeforeCall(nameof(IDiskProvider.DeleteFile), 1, () =>
            {
                added.WriteTo(Path.Combine(_movie.Path, "New", "Added.mkv"));
                File.Delete(changedPath);
                changed.WriteTo(changedPath);
            });
            _faults.IsActive = true;
            Move();
            _faults.IsActive = false;

            _app.GetMovie(_movie.Id).Path.Should().Be(_newPath);
            LibraryState.ReadVideos(_newPath).Should().BeEquivalentTo(contents);
            LibraryState.ReadVideos(_movie.Path).Should().Contain(new[] { added.Content, changed.Content });
            _app.Get<IMultifileStateRepository>().GetWarnings().Should().ContainSingle(w => w.OwnerId == _movie.Id);
        }

        [Test]
        public void should_not_overwrite_a_file_that_appears_at_the_destination_during_the_move()
        {
            var contents = LibraryState.ReadVideos(_movie.Path);
            var path = _app.GetVersions(_movie).First().RelativePath;
            var foreign = TestRelease.Create("1080p.HDTV", "FOREIGN");
            UseOtherDisk();
            Directory.CreateDirectory(_newPath);

            _faults.RunBeforeCall(nameof(IDiskProvider.CopyPermissions), 1, () => foreign.WriteTo(Path.Combine(_newPath, path)));
            _faults.IsActive = true;
            Move();
            _faults.IsActive = false;

            _app.GetMovie(_movie.Id).Path.Should().Be(_movie.Path);
            LibraryState.ReadVideos(_movie.Path).Should().BeEquivalentTo(contents);
            LibraryState.ReadVideos(_otherDisk.Folder).Should().BeEquivalentTo(foreign.Content);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void should_not_lose_a_file_when_the_process_ends_during_a_move(bool isOtherDisk)
        {
            var contents = LibraryState.ReadVideos(_movie.Path);
            var destination = isOtherDisk ? null : _newPath;

            for (var call = 1; call < 100; call++)
            {
                _otherDisk?.Dispose();
                _otherDisk = new SecondDisk();
                _newPath = destination ?? Path.Combine(_otherDisk.Folder, "Movie");

                var hasEnded = MoveUntilCrash(call);
                var movie = _app.GetMovie(_movie.Id);

                LibraryState.ReadVideos(movie.Path).Should().BeEquivalentTo(contents, "every file is there after the end at call {0}", call);
                LibraryState.ShouldBeConsistent(_app, movie, $"after the end at call {call}");
                Directory.GetDirectories(Path.GetDirectoryName(_newPath), ".*").Should().BeEmpty();

                if (!hasEnded)
                {
                    call.Should().BeGreaterThan(4);
                    movie.Path.Should().Be(_newPath);
                    return;
                }

                RestoreFolder(movie.Path, contents);
            }

            Assert.Fail("The move never finished");
        }

        [TestCase(true)]
        [TestCase(false)]
        public void should_not_enter_a_link_to_a_folder(bool isMove)
        {
            var other = Directory.CreateDirectory(Path.Combine(_app.LibraryFolder, "Other")).FullName;
            var video = TestRelease.Create("1080p.HDTV").WriteTo(Path.Combine(other, "Kept.mkv"));
            var date = File.GetLastWriteTimeUtc(video);
            Directory.CreateSymbolicLink(Path.Combine(_movie.Path, "Extras"), "../Other");

            UseOtherDisk();

            if (isMove)
            {
                Move();
                File.Exists(Path.Combine(_newPath, "Extras", "Kept.mkv")).Should().BeTrue();
            }
            else
            {
                _app.Get<IConfigService>().RecycleBin = _otherDisk.Folder;
                _app.Get<IRecycleBinProvider>().DeleteFolder(_movie.Path);
            }

            Directory.Exists(_movie.Path).Should().BeFalse();
            File.GetLastWriteTimeUtc(video).Should().Be(date);
            LibraryState.ReadVideos(other).Should().ContainSingle();
        }

        [TestCase(true)]
        [TestCase(false)]
        public void should_not_delete_the_target_of_a_link(bool isLinkItself)
        {
            var other = Directory.CreateDirectory(Path.Combine(_app.LibraryFolder, "Other")).FullName;
            TestRelease.Create("1080p.HDTV").WriteTo(Path.Combine(other, "Kept.mkv"));
            var link = Path.Combine(_movie.Path, "Extras");
            Directory.CreateSymbolicLink(link, other);

            _app.Get<IConfigService>().RecycleBin = string.Empty;
            _app.Get<IRecycleBinProvider>().DeleteFolder(isLinkItself ? link : _movie.Path);

            File.Exists(link).Should().BeFalse();
            LibraryState.ReadVideos(other).Should().ContainSingle();
        }

        [Test]
        public void should_not_clean_up_the_target_of_a_link_in_the_recycle_bin()
        {
            var other = Directory.CreateDirectory(Path.Combine(_app.LibraryFolder, "Other")).FullName;
            var video = TestRelease.Create("1080p.HDTV").WriteTo(Path.Combine(other, "Kept.mkv"));
            File.SetLastWriteTimeUtc(video, DateTime.UtcNow.AddYears(-1));
            Directory.CreateSymbolicLink(Path.Combine(_app.RecycleBin, "Extras"), other);

            _app.Get<IRecycleBinProvider>().Cleanup();
            File.Exists(video).Should().BeTrue();

            _app.Get<IRecycleBinProvider>().Empty();
            File.Exists(video).Should().BeTrue();
        }

        [Test]
        public void should_refuse_a_destination_whose_library_folder_does_not_exist()
        {
            var contents = LibraryState.ReadVideos(_movie.Path);
            var library = Path.Combine(TempFolder, "not-mounted");
            _app.Get<IRootFolderRepository>().Insert(new RootFolder { Path = library });
            _newPath = Path.Combine(library, "Movie");

            Move();

            Directory.Exists(library).Should().BeFalse();
            _app.GetMovie(_movie.Id).Path.Should().Be(_movie.Path);
            LibraryState.ReadVideos(_movie.Path).Should().BeEquivalentTo(contents);
        }

        [Test]
        public void should_refuse_a_destination_with_a_file_of_the_same_name()
        {
            var name = _app.GetVersions(_movie).First().RelativePath;
            var contents = LibraryState.ReadVideos(_movie.Path);
            Directory.CreateDirectory(_newPath);
            File.WriteAllText(Path.Combine(_newPath, name), "of a person");

            Move();

            _app.GetMovie(_movie.Id).Path.Should().Be(_movie.Path);
            File.ReadAllText(Path.Combine(_newPath, name)).Should().Be("of a person");
            LibraryState.ReadVideos(_movie.Path).Should().BeEquivalentTo(contents);
        }

        [Test]
        public void should_restore_the_path_when_the_folder_is_not_available()
        {
            var hidden = _movie.Path + "-hidden";
            Directory.Move(_movie.Path, hidden);

            Move();

            Directory.Move(hidden, _movie.Path);
            _app.GetMovie(_movie.Id).Path.Should().Be(_movie.Path);
            LibraryState.ShouldBeConsistent(_app, _movie, "after the folder is back");
        }

        [Test]
        public void should_not_mix_two_deleted_folders_in_the_recycle_bin()
        {
            var name = _app.GetVersions(_movie).First().RelativePath;
            var older = Path.Combine(_app.RecycleBin, Path.GetFileName(_movie.Path));
            Directory.CreateDirectory(older);
            File.WriteAllText(Path.Combine(older, name), "deleted before");

            _app.Get<IRecycleBinProvider>().DeleteFolder(_movie.Path);

            File.ReadAllText(Path.Combine(older, name)).Should().Be("deleted before");
            LibraryState.ReadVideos(_app.RecycleBin).Should().HaveCount(3);
        }

        [Test]
        public void should_find_every_file_when_a_scan_waits_during_a_move()
        {
            var contents = LibraryState.ReadVideos(_movie.Path);
            var added = TestRelease.Create("1080p.HDTV", "ADDED");
            var loadedMovie = _app.GetMovie(_movie.Id);
            var scan = new Thread(() => _app.Get<IDiskScanService>().Scan(loadedMovie));
            UseOtherDisk();

            _faults.RunBeforeCall(nameof(IDiskProvider.DeleteFile), 1, () =>
            {
                added.WriteTo(Path.Combine(_movie.Path, "Added.mkv"));
                scan.Start();
            });
            _faults.IsActive = true;
            Move();
            _faults.IsActive = false;
            scan.Join();

            var moved = _app.GetMovie(_movie.Id);
            moved.Path.Should().Be(_newPath);
            LibraryState.ReadVideos(_newPath).Should().BeEquivalentTo(contents);
            LibraryState.ShouldBeConsistent(_app, moved, "after the scan");
            _app.GetVersions(moved).Should().OnlyContain(v => v.IsReplaceable);
        }

        [Test]
        public void should_not_save_an_old_path_after_a_move()
        {
            var loadedMovie = _app.GetMovie(_movie.Id);
            loadedMovie.Tags = new HashSet<int> { 7 };
            Move();

            _app.Get<IMovieService>().UpdateMovie(loadedMovie);
            _app.GetMovie(_movie.Id).Path.Should().Be(_newPath);

            loadedMovie.Path = _movie.Path;
            _app.Get<IMovieService>().UpdateMovie(new List<Movie> { loadedMovie }, true);
            _app.Get<IMovieRepository>().Update(loadedMovie);

            var stored = _app.GetMovie(_movie.Id);
            stored.Path.Should().Be(_newPath);
            stored.Tags.Should().BeEquivalentTo(new[] { 7 });
            _app.Scan(stored);
            LibraryState.ShouldBeConsistent(_app, stored, "after a scan with the stored path");
            _app.GetVersions(stored).Should().OnlyContain(v => v.IsReplaceable);
        }

        [Test]
        public void should_not_save_a_new_path_without_known_files_when_the_library_is_not_mounted()
        {
            var other = _app.AddMovie(_app.Get<IQualityProfileRepository>().All().First(), "Second Lake");
            var release = TestRelease.Create("1080p.WEB-DL");
            var disk = _app.LibraryFolder + "-disk";
            release.WriteTo(_app.PathOf(other, release.Title + ".mkv"));
            Directory.Move(_app.LibraryFolder, disk);
            Directory.CreateDirectory(_app.LibraryFolder);

            _app.MoveOwner(other, _newPath);

            Directory.Delete(_app.LibraryFolder, true);
            Directory.Move(disk, _app.LibraryFolder);
            _app.GetMovie(other.Id).Path.Should().Be(other.Path);
            _app.Scan(other);
            _app.GetVersions(other).Should().ContainSingle();
            ExceptionVerification.IgnoreWarns();
        }

        /// <summary>The folder below the mount can still contain an old folder of the movie.</summary>
        [Test]
        public void should_not_move_an_old_folder_when_the_library_is_not_mounted()
        {
            var other = _app.AddMovie(_app.Get<IQualityProfileRepository>().All().First(), "Second Lake");
            var oldRelease = TestRelease.Create("720p.WEB-DL");
            var oldFile = _app.PathOf(_movie, oldRelease.Title + ".mkv");
            var disk = _app.LibraryFolder + "-disk";
            _app.ImportDownload(other, TestRelease.Create("1080p.WEB-DL"), ReleaseSourceType.InteractiveSearch).Single().Errors.Should().BeEmpty();
            var before = _app.GetVersions(_movie).Select(v => v.RelativePath).ToList();
            UseOtherDisk();
            Directory.Move(_app.LibraryFolder, disk);
            oldRelease.WriteTo(oldFile);

            _app.MoveOwner(_movie, _newPath);

            _app.GetMovie(_movie.Id).Path.Should().Be(_movie.Path);
            File.Exists(oldFile).Should().BeTrue();
            Directory.Exists(_newPath).Should().BeFalse();
            Directory.Delete(_app.LibraryFolder, true);
            Directory.Move(disk, _app.LibraryFolder);
            _app.MoveOwner(_movie, _newPath);
            _app.GetMovie(_movie.Id).Path.Should().Be(_newPath);
            before.Should().OnlyContain(name => File.Exists(Path.Combine(_newPath, name)));
            ExceptionVerification.ExpectedErrors(1);
            ExceptionVerification.IgnoreWarns();
        }

        [Test]
        public void should_not_save_a_new_path_when_a_scan_did_not_find_the_files()
        {
            var other = _app.AddMovie(_app.Get<IQualityProfileRepository>().All().First(), "Second Lake");
            var release = TestRelease.Create("1080p.WEB-DL");
            var away = Path.Combine(TempFolder, "away");
            _app.ImportDownload(other, release, ReleaseSourceType.InteractiveSearch).Single().Errors.Should().BeEmpty();
            Directory.Move(other.Path, away);
            _app.Scan(other);
            _app.GetVersions(other).Should().BeEmpty();

            _app.MoveOwner(other, _newPath);

            _app.GetMovie(other.Id).Path.Should().Be(other.Path);
            Directory.Move(away, other.Path);
            _app.Scan(other);
            _app.GetVersions(other).Should().ContainSingle();
            ExceptionVerification.IgnoreWarns();
        }

        [TestCase(true, 2)]
        [TestCase(false, 1)]
        public void should_warn_where_the_files_are_when_a_movie_is_removed_during_a_move(bool hasTemporaryFolder, int warnings)
        {
            var temporaryPath = Path.Combine(TempFolder, "temporary");
            var before = Directory.GetFiles(_movie.Path);

            if (hasTemporaryFolder)
            {
                Directory.CreateDirectory(temporaryPath);
            }

            _app.Get<IMultifileStateRepository>().SaveFolderMove(_movie.Id, new FolderMove
            {
                Source = _movie.Path,
                Destination = _newPath,
                TemporaryPath = temporaryPath,
                Step = FolderMoveStep.Copying
            });

            _app.RemoveOwner(_movie, false);

            _app.GetOwners().Should().NotContain(m => m.Id == _movie.Id);
            Directory.GetFiles(_movie.Path).Should().BeEquivalentTo(before);
            ExceptionVerification.ExpectedWarns(warnings);
        }

        [Test]
        public void should_not_save_an_old_path_with_a_list_of_movies_and_automatic_tags()
        {
            _app.Get<IAutoTaggingRepository>().Insert(new AutoTag { Name = "Every movie", Specifications = new List<IAutoTaggingSpecification>(), Tags = new HashSet<int> { 3 } });
            var loadedMovies = _app.GetOwners();
            Move();

            _app.Get<IMovieService>().UpdateMovie(loadedMovies, true);

            _app.GetMovie(_movie.Id).Path.Should().Be(_newPath);
        }

        [Test]
        public void should_keep_a_folder_that_another_movie_uses_through_a_second_path()
        {
            var contents = LibraryState.ReadVideos(_movie.Path);
            using var otherPath = new OtherPath(_app.LibraryFolder, Path.Combine(TempFolder, "other-library"));
            var other = _app.AddMovie(_app.Get<IQualityProfileRepository>().All().First(), "Second Lake");
            other.Path = Path.Combine(otherPath.Path, Path.GetFileName(_movie.Path));
            _app.Get<IMovieService>().UpdatePath(other);

            _app.RemoveOwner(_movie, true);

            LibraryState.ReadVideos(_movie.Path).Should().BeEquivalentTo(contents);
            ExceptionVerification.IgnoreErrors();
        }

        private void UseOtherDisk()
        {
            _otherDisk = new SecondDisk();
            _newPath = Path.Combine(_otherDisk.Folder, "Movie");
        }

        /// <summary>End the process at this call of a move, start the app again, and return whether the process has ended.</summary>
        private bool MoveUntilCrash(int call)
        {
            _app.Dispose();
            _faults = new FaultInjector(call, FaultMoment.AfterCall);
            _app = new MultifileTestApp(TempFolder, _faults);
            _faults.IsActive = true;

            try
            {
                Move();
            }
            catch (ProcessEndedException)
            {
            }

            _app.Dispose();
            _app = new MultifileTestApp(TempFolder);

            return _faults.HasFailed;
        }

        /// <summary>Put the files back into the first folder, without copies from an earlier try.</summary>
        private void RestoreFolder(string currentPath, List<string> contents)
        {
            if (currentPath != _movie.Path)
            {
                if (Directory.Exists(_movie.Path))
                {
                    Directory.Delete(_movie.Path, true);
                }

                Directory.CreateDirectory(_movie.Path);
                Directory.GetFiles(currentPath).ToList().ForEach(f => File.Copy(f, Path.Combine(_movie.Path, Path.GetFileName(f))));

                var movie = _app.GetMovie(_movie.Id);
                movie.Path = _movie.Path;
                _app.Get<IMovieService>().UpdatePath(movie);
            }

            if (Directory.Exists(_newPath))
            {
                Directory.Delete(_newPath, true);
            }

            LibraryState.ReadVideos(_movie.Path).Should().BeEquivalentTo(contents);
        }

        private void Move()
        {
            _app.Get<IExecute<MoveMovieCommand>>().Execute(new MoveMovieCommand
            {
                MovieId = _movie.Id,
                SourcePath = _movie.Path,
                DestinationPath = _newPath
            });
        }
    }
}
