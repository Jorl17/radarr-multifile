using System;
using System.IO;
using FluentAssertions;
using Moq;
using NUnit.Framework;
using NzbDrone.Common.Disk;
using NzbDrone.Core.Movies;
using NzbDrone.Core.Movies.Commands;
using NzbDrone.Core.Multifile.Movies;
using NzbDrone.Core.Test.Framework;
using NzbDrone.Test.Common;

namespace NzbDrone.Core.Test.Multifile
{
    /// <summary>
    /// The path of a movie when an error interrupts the move of its folder. We use mocks
    /// to have the error at an exact moment.
    /// </summary>
    [TestFixture]
    public class FolderMovePathFixture : CoreTest<MoveMovieService>
    {
        private Movie _movie;
        private MoveMovieCommand _command;

        [SetUp]
        public void Setup()
        {
            _command = new MoveMovieCommand
            {
                MovieId = 1,
                SourcePath = "/movies/quiet harbour".AsOsAgnostic(),
                DestinationPath = "/movies/Quiet Harbour".AsOsAgnostic()
            };
            _movie = new Movie { Id = 1, Path = _command.DestinationPath };

            Mocker.GetMock<IMovieService>().Setup(s => s.GetMovie(1)).Returns(_movie);
            Mocker.GetMock<IDiskProvider>().Setup(s => s.FolderExists(It.IsAny<string>())).Returns(true);

            // Like the real service, use the path of the source until the files are moved.
            Mocker.GetMock<IMovieFolderMoves>()
                  .Setup(s => s.Start(_movie, _command.SourcePath, _command.DestinationPath))
                  .Callback(() => _movie.Path = _command.SourcePath)
                  .Returns(Mock.Of<IDisposable>());
        }

        [Test]
        public void should_keep_the_path_when_an_error_follows_the_move()
        {
            var moveLock = new Mock<IDisposable>();
            moveLock.Setup(l => l.Dispose()).Throws<IOException>();
            Mocker.GetMock<IMovieFolderMoves>()
                  .Setup(s => s.Start(_movie, _command.SourcePath, _command.DestinationPath))
                  .Returns(moveLock.Object);

            _movie.Path = _command.DestinationPath;
            Subject.Execute(_command);

            _movie.Path.Should().Be(_command.DestinationPath);
            ExceptionVerification.ExpectedErrors(1);
        }

        [Test]
        public void should_restore_the_old_path_when_the_move_fails()
        {
            Mocker.GetMock<IDiskTransferService>()
                  .Setup(s => s.TransferFolder(It.IsAny<string>(), It.IsAny<string>(), TransferMode.Move))
                  .Throws<IOException>();

            Subject.Execute(_command);

            _movie.Path.Should().Be(_command.SourcePath);
            ExceptionVerification.ExpectedErrors(1);
        }
    }
}
