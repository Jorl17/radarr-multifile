using System.Data;
using Dapper;
using NzbDrone.Core.Datastore;
using NzbDrone.Core.MediaFiles;
using NzbDrone.Core.Messaging.Events;

namespace NzbDrone.Core.Multifile.Movies
{
    public interface IMainMovieFileRepository
    {
        /// <summary>Insert the official row of a file and link the movie to it, in one transaction.</summary>
        MovieFile InsertAndLink(MovieFile movieFile);
    }

    public class MainMovieFileRepository : BasicRepository<MovieFile>, IMainMovieFileRepository
    {
        public MainMovieFileRepository(IMainDatabase database, IEventAggregator eventAggregator)
            : base(database, eventAggregator)
        {
        }

        public MovieFile InsertAndLink(MovieFile movieFile)
        {
            using var connection = _database.OpenConnection();
            using var transaction = connection.BeginTransaction(IsolationLevel.ReadCommitted);

            movieFile = Insert(connection, transaction, movieFile);

            connection.Execute(
                @"UPDATE ""Movies"" SET ""MovieFileId"" = @fileId WHERE ""Id"" = @movieId",
                new { fileId = movieFile.Id, movieId = movieFile.MovieId },
                transaction);

            transaction.Commit();

            return movieFile;
        }
    }
}
