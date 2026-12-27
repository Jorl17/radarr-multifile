using System.Linq;
using NLog;
using NzbDrone.Core.MediaFiles;
using NzbDrone.Core.Movies;
using NzbDrone.Core.Multifile.Files;

namespace NzbDrone.Core.Multifile.Movies
{
    public interface IMovieFolderDeletions
    {
        /// <summary>
        /// Delete the folder of a movie that was removed from the library. This can run
        /// long after the removal, so we check the folder again. When something changed,
        /// log the reason and leave the folder.
        /// </summary>
        void Delete(Movie movie);
    }

    public class MovieFolderDeletions : IMovieFolderDeletions
    {
        private readonly IMovieRepository _movieRepository;
        private readonly IMovieFileProtection _fileProtection;
        private readonly IMovieLibraryFolders _libraryFolders;
        private readonly IRecycleBinProvider _recycleBinProvider;
        private readonly IRecycleBinPaths _recycleBinPaths;
        private readonly IVersionFiles _versionFiles;
        private readonly IFileIdentities _identities;
        private readonly IOwnerLocks _ownerLocks;
        private readonly Logger _logger;

        public MovieFolderDeletions(IMovieRepository movieRepository,
                                    IMovieFileProtection fileProtection,
                                    IMovieLibraryFolders libraryFolders,
                                    IRecycleBinProvider recycleBinProvider,
                                    IRecycleBinPaths recycleBinPaths,
                                    IVersionFiles versionFiles,
                                    IFileIdentities identities,
                                    IOwnerLocks ownerLocks,
                                    Logger logger)
        {
            _movieRepository = movieRepository;
            _fileProtection = fileProtection;
            _libraryFolders = libraryFolders;
            _recycleBinProvider = recycleBinProvider;
            _recycleBinPaths = recycleBinPaths;
            _versionFiles = versionFiles;
            _identities = identities;
            _ownerLocks = ownerLocks;
            _logger = logger;
        }

        public void Delete(Movie movie)
        {
            using var ownerLock = _ownerLocks.Enter(movie.Id);
            var reason = FindReasonToKeep(movie);

            if (reason != null)
            {
                _logger.Error("Not deleting the folder '{0}': {1}", movie.Path, reason);
                return;
            }

            if (_versionFiles.FolderExists(movie.Path))
            {
                _recycleBinProvider.DeleteFolder(movie.Path);
            }
        }

        private string FindReasonToKeep(Movie movie)
        {
            if (_movieRepository.AllMoviePaths().Values.Any(path => _identities.IsInside(movie.Path, path) == true))
            {
                return "another movie uses it";
            }

            // The movie is already removed from the database, so this checks the files of the other movies.
            if (!_libraryFolders.CanReceive(movie, movie.Path))
            {
                return "none of the known files is in the library folder. Is its disk mounted?";
            }

            if (_recycleBinPaths.IsUnavailable)
            {
                return "the recycle bin is not available";
            }

            return _fileProtection.HasChanged(movie) ? "its videos changed after the list sync checked them" : null;
        }
    }
}
