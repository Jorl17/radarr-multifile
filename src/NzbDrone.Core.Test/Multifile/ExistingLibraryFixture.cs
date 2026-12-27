using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FluentAssertions;
using Moq;
using NUnit.Framework;
using NzbDrone.Common;
using NzbDrone.Common.EnvironmentInfo;
using NzbDrone.Core.Lifecycle;
using NzbDrone.Core.Messaging.Commands;
using NzbDrone.Core.Messaging.Events;
using NzbDrone.Core.Movies;
using NzbDrone.Core.Multifile.Movies;
using NzbDrone.Core.Multifile.Storage;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Profiles.Qualities;
using NzbDrone.Test.Common;

namespace NzbDrone.Core.Test.Multifile
{
    /// <summary>
    /// The first start on the database of the official build. That database has one
    /// row for each movie, and the folders contain more copies.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class ExistingLibraryFixture : TestBase
    {
        private const int UhdCopy = 1;
        private const int HdCopy = 2;

        private const string Unreadable = "DVDRip";

        private Movie _uhdAndHd;
        private Movie _twoUhd;
        private Movie _unreadable;
        private Movie _single;

        [SetUp]
        public void SetUp()
        {
            using (var app = new MultifileTestApp(TempFolder))
            {
                var profile = app.Configure();

                _uhdAndHd = AddMovie(app, profile, "Quiet Harbour", 2019, "1080p.BluRay", "2160p.WEB-DL");
                _twoUhd = AddMovie(app, profile, "Paper Lanterns", 2015, "2160p.BluRay", "2160p.WEB-DL");
                _unreadable = AddMovie(app, profile, "Slow River", 2011, "1080p.BluRay", Unreadable);
                _single = AddMovie(app, profile, "Red Umbrella", 2007, "720p.WEB-DL");

                app.Get<IMultifileFileRepository>().Purge();
            }

            File.Delete(Path.Combine(TempFolder, "config", "multifile.id"));
            Environment.SetEnvironmentVariable(MultifileDatabaseSetup.AdoptVariable, "true");
        }

        [TearDown]
        public void TearDown()
        {
            Environment.SetEnvironmentVariable(MultifileDatabaseSetup.AdoptVariable, null);
        }

        [Test]
        public void should_queue_the_first_scan_once()
        {
            using var app = new MultifileTestApp(TempFolder);
            var services = new Mock<IServiceFactory>();

            // The command queue reads the stored commands during the same event.
            services.Setup(s => s.BuildAll<IHandle<ApplicationStartedEvent>>()).Returns(new IHandle<ApplicationStartedEvent>[]
            {
                app.Get<IEnumerable<IHandle<ApplicationStartedEvent>>>().OfType<MovieFirstScanService>().Single(),
                (IHandle<ApplicationStartedEvent>)app.Get<IManageCommandQueue>()
            });

            new EventAggregator(TestLogger, services.Object, Mock.Of<IRuntimeInfo>()).PublishEvent(new ApplicationStartedEvent());

            app.Get<IManageCommandQueue>().All().Count(c => c.Name == new FirstScanCommand().Name).Should().Be(1);
        }

        [Test]
        public void should_keep_every_file_and_measure_its_copy()
        {
            using var app = new MultifileTestApp(TempFolder);

            RunFirstScan(app);

            CopiesOf(app, _uhdAndHd).Should().BeEquivalentTo(new int?[] { HdCopy, UhdCopy });
            CopiesOf(app, _twoUhd).Should().BeEquivalentTo(new int?[] { UhdCopy, UhdCopy });
            CopiesOf(app, _unreadable).Should().BeEquivalentTo(new int?[] { HdCopy, null });
            CopiesOf(app, _single).Should().BeEquivalentTo(new int?[] { HdCopy });

            foreach (var movie in new[] { _uhdAndHd, _twoUhd, _unreadable, _single })
            {
                app.GetVersions(movie).Should().OnlyContain(v => !v.IsReplaceable);
                LibraryState.ShouldBeConsistent(app, movie, "after the first scan");
            }
        }

        [Test]
        public void should_not_change_any_file()
        {
            var before = ReadFiles();

            using (var app = new MultifileTestApp(TempFolder))
            {
                RunFirstScan(app);
            }

            ReadFiles().Should().Equal(before);
        }

        [Test]
        public void should_refuse_automatic_grabs_until_the_scan_has_finished()
        {
            using var app = new MultifileTestApp(TempFolder);
            app.AddMovie(app.GetMovie(_single.Id).QualityProfile, "Blue Staircase", 2021);

            GetRejections(app).Should().Contain(r => r.Contains("not scanned yet"));
            RunFirstScan(app);
            GetRejections(app).Should().BeEmpty();
        }

        [Test]
        public void should_continue_after_a_restart()
        {
            using (var app = new MultifileTestApp(TempFolder))
            {
                // The process ends during the scan of the second movie.
                app.Get<IFirstScan>().Start(_uhdAndHd.Id);
                app.Scan(_uhdAndHd);
                app.Get<IFirstScan>().Start(_twoUhd.Id);
            }

            using (var app = new MultifileTestApp(TempFolder))
            {
                app.Get<IFirstScan>().GetState().LastOwnerId.Should().Be(_twoUhd.Id);
                app.GetVersions(_twoUhd).Should().HaveCount(1);

                RunFirstScan(app);

                app.Get<IFirstScan>().GetState().Should().BeNull();
                app.GetVersions(_uhdAndHd).Should().HaveCount(2);
                app.GetVersions(_twoUhd).Should().HaveCount(2);
                app.GetVersions(_unreadable).Should().HaveCount(2);
            }
        }

        [Test]
        public void should_wait_only_for_the_movies_on_a_missing_disk_after_the_scan()
        {
            using var app = new MultifileTestApp(TempFolder);
            var hidden = app.LibraryFolder + "-hidden";
            var empty = app.AddMovie(app.GetMovie(_single.Id).QualityProfile, "Blue Staircase", 2021);

            Directory.Move(app.LibraryFolder, hidden);
            RunFirstScan(app);
            GetRejections(app).Should().Contain(r => r.Contains("not scanned yet"));
            app.GetVersions(_uhdAndHd).Should().HaveCount(1);

            Directory.Move(hidden, app.LibraryFolder);
            app.Scan(_uhdAndHd);
            app.Scan(empty);

            app.GetVersions(_uhdAndHd).Should().HaveCount(2);
            GetRejections(app).Should().BeEmpty();
            app.Get<IFirstScan>().BlocksAutomaticGrab(_twoUhd.Id).Should().BeTrue();
        }

        [Test]
        public void should_queue_the_scan_at_startup_only_when_it_is_open()
        {
            using var app = new MultifileTestApp(TempFolder);

            app.Publish<MovieFirstScanService, ApplicationStartedEvent>(new ApplicationStartedEvent());
            app.Get<IManageCommandQueue>().All().Count(c => c.Name == "FirstScan").Should().Be(1);

            RunFirstScan(app);
            app.Get<IFirstScan>().GetState().Should().BeNull();
        }

        private static Movie AddMovie(MultifileTestApp app, QualityProfile profile, string title, int year, params string[] versions)
        {
            var movie = app.AddMovie(profile, title, year);
            var name = $"{title.Replace(' ', '.')}.{year}";
            var releases = versions.Select(v => v == Unreadable ? TestRelease.CreateUnreadable(v, name) : TestRelease.Create(v, name: name)).ToList();

            app.ImportDownload(movie, releases[0], ReleaseSourceType.Rss).Single().Errors.Should().BeEmpty();

            foreach (var release in releases.Skip(1))
            {
                release.WriteTo(app.PathOf(movie, release.Title + ".mkv"));
            }

            return movie;
        }

        private static void RunFirstScan(MultifileTestApp app)
        {
            app.Get<IExecute<FirstScanCommand>>().Execute(new FirstScanCommand());
        }

        private static List<int?> CopiesOf(MultifileTestApp app, Movie movie)
        {
            return app.GetVersions(movie).Select(v => v.CopyId).ToList();
        }

        private static List<string> GetRejections(MultifileTestApp app)
        {
            return app.GetRejections(TestRelease.Create("1080p.BluRay", name: "Blue.Staircase.2021"));
        }

        private Dictionary<string, string> ReadFiles()
        {
            return Directory.GetFiles(Path.Combine(TempFolder, "library"), "*", SearchOption.AllDirectories)
                .Order()
                .ToDictionary(path => path, path => $"{File.GetLastWriteTimeUtc(path):O} {File.ReadAllText(path)}");
        }
    }
}
