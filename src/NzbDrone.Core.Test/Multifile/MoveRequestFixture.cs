using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using DryIoc;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Moq;
using NUnit.Framework;
using NzbDrone.Core.Messaging.Commands;
using NzbDrone.Core.Movies;
using NzbDrone.Core.Movies.Commands;
using NzbDrone.Core.Multifile;
using NzbDrone.Core.Multifile.Files;
using NzbDrone.Core.Multifile.Storage;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Profiles.Qualities;
using NzbDrone.Core.RootFolders;
using NzbDrone.SignalR;
using NzbDrone.Test.Common;
using Radarr.Api.V3.Movies;
using Radarr.Http;

namespace NzbDrone.Core.Test.Multifile
{
    /// <summary>Changes of the path through the controllers, with and without a move of the files.</summary>
    [TestFixture]
    [NonParallelizable]
    public class MoveRequestFixture : TestBase
    {
        private static readonly string[] Titles = { "Quiet Harbour", "Second Lake", "Third Field" };

        private Mock<IBroadcastSignalRMessage> _broadcaster;
        private MultifileTestApp _app;
        private List<Movie> _movies;
        private Dictionary<int, List<string>> _contents;
        private string _secondLibrary;

        [SetUp]
        public void SetUp()
        {
            _broadcaster = new Mock<IBroadcastSignalRMessage>();
            _broadcaster.Setup(b => b.IsConnected).Returns(true);
            _app = CreateApp();
            _secondLibrary = Directory.CreateDirectory(Path.Combine(TempFolder, "second-library")).FullName;

            var profile = _app.Configure();
            _app.Get<IRootFolderRepository>().Insert(new RootFolder { Path = _secondLibrary });
            _movies = Titles.Select(title => _app.AddMovie(profile, title)).ToList();

            foreach (var movie in _movies)
            {
                _app.ImportDownload(movie, TestRelease.Create("1080p.WEB-DL", name: movie.Title.Replace(' ', '.') + ".2019"), ReleaseSourceType.Rss);
            }

            _contents = _movies.ToDictionary(m => m.Id, m => LibraryState.ReadVideos(m.Path));
            _contents.Values.Should().OnlyContain(c => c.Count == 1);
        }

        [TearDown]
        public void TearDown()
        {
            _app.Dispose();
            ExceptionVerification.IgnoreErrors();
            ExceptionVerification.IgnoreWarns();
        }

        [Test]
        public void should_find_every_file_when_the_app_ends_during_a_bulk_move()
        {
            var command = RequestBulkMove();
            var faults = new FaultInjector();
            _app.Dispose();
            _app = CreateApp(faults);

            // Each move saves two steps, so this is the second movie.
            faults.EndAtCall(nameof(IMultifileStateRepository.SaveFolderMove), 4);
            faults.IsActive = true;
            Execute(command);
            faults.IsActive = false;
            _app.Dispose();
            _app = CreateApp();

            FilesShouldBeAtTheirPaths();
            _app.GetMovie(_movies[0].Id).Path.Should().StartWith(_secondLibrary);
            _app.GetMovie(_movies[1].Id).Path.Should().Be(_movies[1].Path);
            _app.GetMovie(_movies[2].Id).Path.Should().Be(_movies[2].Path);
        }

        [Test]
        public void should_move_the_other_movies_when_one_was_removed()
        {
            var command = RequestBulkMove();
            _app.RemoveOwner(_movies[1], false);

            Execute(command);

            FilesShouldBeAtTheirPaths();
            _app.GetOwners().Should().OnlyContain(m => m.Path.StartsWith(_secondLibrary));
        }

        [Test]
        public void should_move_the_other_movies_when_one_is_refused()
        {
            var refused = _movies[1];
            var video = _app.GetVersions(refused).Single().RelativePath;
            var foreign = TestRelease.Create("1080p.HDTV", "FOREIGN").WriteTo(Path.Combine(_secondLibrary, Path.GetFileName(refused.Path), video));

            Execute(RequestBulkMove());

            FilesShouldBeAtTheirPaths();
            File.Exists(foreign).Should().BeTrue();
            _app.GetMovie(refused.Id).Path.Should().Be(refused.Path);
            _app.GetOwners().Where(m => m.Id != refused.Id).Should().OnlyContain(m => m.Path.StartsWith(_secondLibrary));
        }

        [Test]
        public void should_scan_a_movie_that_waits_for_its_move()
        {
            var command = RequestBulkMove();

            _app.Scan(_movies[2]);
            Execute(command);

            FilesShouldBeAtTheirPaths();
            _app.GetVersions(_movies[2]).Should().OnlyContain(v => v.IsReplaceable);
        }

        [Test]
        public void should_send_the_new_path_when_the_files_of_one_movie_are_moved()
        {
            var movie = _movies[0];
            var newPath = Path.Combine(_secondLibrary, "New name");
            var resource = ReadResource(movie);
            resource.Path = newPath;
            resource.Monitored = false;

            Get<MovieController>().UpdateMovie(resource, true);

            ReadResource(movie).Path.Should().Be(movie.Path);
            ReadResource(movie).Monitored.Should().BeFalse();

            var command = FindCommand<MoveMovieCommand>();
            _app.Get<IExecute<MoveMovieCommand>>().Execute(command);
            _app.WaitUntilIdle();

            ReadResource(movie).Path.Should().Be(newPath);
            FilesShouldBeAtTheirPaths();
            FindLastSentPath(movie).Should().Be(newPath);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void should_save_a_path_that_a_person_changes_without_moving_the_files(bool isEditor)
        {
            var movie = _movies[0];
            var newPath = Path.Combine(_secondLibrary, Path.GetFileName(movie.Path));
            Directory.Move(movie.Path, newPath);

            ChangePath(movie, newPath, isEditor);

            _app.GetMovie(movie.Id).Path.Should().Be(newPath);
            _app.Get<IManageCommandQueue>().All().Should().BeEmpty();
            FilesShouldBeAtTheirPaths();
        }

        [TestCase(true)]
        [TestCase(false)]
        public void should_refuse_a_new_path_while_another_thread_works_on_the_movie(bool isEditor)
        {
            var movie = _movies[0];
            using var isLocked = new ManualResetEventSlim();
            using var isDone = new ManualResetEventSlim();
            var other = new Thread(() =>
            {
                using (_app.Get<IOwnerLocks>().Enter(movie.Id))
                {
                    isLocked.Set();
                    isDone.Wait();
                }
            });

            other.Start();
            isLocked.Wait();

            Assert.Throws<MultifileConflictException>(() => ChangePath(movie, Path.Combine(_secondLibrary, Path.GetFileName(movie.Path)), isEditor));

            isDone.Set();
            other.Join();
            _app.GetMovie(movie.Id).Path.Should().Be(movie.Path);
        }

        [Test]
        public void should_save_the_new_path_of_a_movie_without_files()
        {
            var movie = _app.AddMovie(_app.Get<IQualityProfileRepository>().All().First(), "Empty Room");

            Get<MovieEditorController>().SaveAll(new MovieEditorResource { MovieIds = new List<int> { movie.Id }, RootFolderPath = _secondLibrary, MoveFiles = true });
            Execute(FindCommand<BulkMoveMovieCommand>());

            _app.GetMovie(movie.Id).Path.Should().StartWith(_secondLibrary);
            FindLastSentPath(movie).Should().StartWith(_secondLibrary);
        }

        private MultifileTestApp CreateApp(FaultInjector faults = null)
        {
            return new MultifileTestApp(TempFolder, faults, replaceServices: container =>
            {
                container.RegisterInstance(_broadcaster.Object);
                container.RegisterMany<MovieController>(Reuse.Singleton);
                container.Register<MovieEditorController>(Reuse.Singleton);
            });
        }

        private T Get<T>()
            where T : ControllerBase
        {
            var controller = _app.Get<T>();
            controller.Url = Mock.Of<IUrlHelper>();

            return controller;
        }

        private BulkMoveMovieCommand RequestBulkMove()
        {
            Get<MovieEditorController>().SaveAll(new MovieEditorResource { MovieIds = _movies.Select(m => m.Id).ToList(), RootFolderPath = _secondLibrary, MoveFiles = true });

            _app.GetOwners().Select(m => m.Path).Should().Equal(_movies.Select(m => m.Path), "the files are still there");

            return FindCommand<BulkMoveMovieCommand>();
        }

        /// <summary>Return the path in the last message to the open pages about the movie.</summary>
        private string FindLastSentPath(Movie movie)
        {
            return _broadcaster.Invocations
                .Select(i => i.Arguments.OfType<SignalRMessage>().SingleOrDefault()?.Body)
                .OfType<ResourceChangeMessage<MovieResource>>()
                .Last(m => m.Resource?.Id == movie.Id)
                .Resource.Path;
        }

        private T FindCommand<T>()
            where T : Command
        {
            return (T)_app.Get<IManageCommandQueue>().All().Single(c => c.Body is T).Body;
        }

        private void Execute(BulkMoveMovieCommand command)
        {
            _app.Get<IExecute<BulkMoveMovieCommand>>().Execute(command);
        }

        private MovieResource ReadResource(Movie movie)
        {
            return _app.GetMovie(movie.Id).ToResource(0);
        }

        private void ChangePath(Movie movie, string newPath, bool isEditor)
        {
            if (isEditor)
            {
                Get<MovieEditorController>().SaveAll(new MovieEditorResource { MovieIds = new List<int> { movie.Id }, RootFolderPath = Path.GetDirectoryName(newPath) });
                return;
            }

            var resource = ReadResource(movie);
            resource.Path = newPath;
            Get<MovieController>().UpdateMovie(resource);
        }

        private void FilesShouldBeAtTheirPaths()
        {
            foreach (var movie in _app.GetOwners())
            {
                LibraryState.ReadVideos(movie.Path).Should().BeEquivalentTo(_contents[movie.Id]);
                LibraryState.ShouldBeConsistent(_app, movie, "after the request");
            }
        }
    }
}
