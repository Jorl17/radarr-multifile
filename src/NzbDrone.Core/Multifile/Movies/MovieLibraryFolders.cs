using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using NzbDrone.Common.Extensions;
using NzbDrone.Core.MediaFiles;
using NzbDrone.Core.Movies;
using NzbDrone.Core.Multifile.Files;
using NzbDrone.Core.Multifile.Storage;
using NzbDrone.Core.RootFolders;

namespace NzbDrone.Core.Multifile.Movies
{
    /// <summary>
    /// Finds out whether the disk of a library folder is mounted. When it is not, the
    /// folder usually still exists and is empty. We compare it with the files in the
    /// database, so we do not have to write a file into the library.
    /// </summary>
    public interface IMovieLibraryFolders
    {
        /// <summary>Throw OwnerNotReadyException when the disk of the movie is not mounted.</summary>
        void EnsureAvailable(Movie movie);

        /// <summary>Do the same check for a folder of the movie that can differ from the saved path.</summary>
        void EnsureAvailable(Movie movie, string moviePath);

        /// <summary>
        /// Return whether the library folder of a path is mounted. Use this for the new path
        /// of a movie, where its files are not there yet, and for a movie that was removed.
        /// </summary>
        bool CanReceive(Movie movie, string destinationPath);
    }

    public class MovieLibraryFolders : IMovieLibraryFolders
    {
        private enum KnownFiles
        {
            None,
            Found,
            OnlyMissingOfThisMovie,
            Missing
        }

        private readonly IRootFolderService _rootFolderService;
        private readonly IMovieRepository _movieRepository;
        private readonly IMediaFileRepository _mediaFileRepository;
        private readonly IMultifileFileRepository _multifileFileRepository;
        private readonly IVersionFiles _versionFiles;

        // One file per library folder that existed at the last check, to avoid
        // reading every row for each movie of a scan.
        private readonly ConcurrentDictionary<string, string> _lastFoundFiles = new();

        public MovieLibraryFolders(IRootFolderService rootFolderService,
                                   IMovieRepository movieRepository,
                                   IMediaFileRepository mediaFileRepository,
                                   IMultifileFileRepository multifileFileRepository,
                                   IVersionFiles versionFiles)
        {
            _rootFolderService = rootFolderService;
            _movieRepository = movieRepository;
            _mediaFileRepository = mediaFileRepository;
            _multifileFileRepository = multifileFileRepository;
            _versionFiles = versionFiles;
        }

        public void EnsureAvailable(Movie movie)
        {
            EnsureAvailable(movie, movie.Path);
        }

        public void EnsureAvailable(Movie movie, string moviePath)
        {
            var root = _rootFolderService.GetBestRootFolderPath(moviePath);

            var isAvailable = _versionFiles.FolderExists(root) && FindKnownFiles(root, movie.Id) switch
            {
                KnownFiles.OnlyMissingOfThisMovie => _versionFiles.FolderExists(moviePath),
                KnownFiles.Missing => false,
                _ => true
            };

            if (!isAvailable)
            {
                throw new OwnerNotReadyException($"None of the known files is in the library folder '{root}'. Is its disk mounted, and are the files at this path? " +
                    "If the files have new names, remove every movie in this folder without deleting the files. " +
                    "Then add them again from the same folders with Library Import, not with Add New");
            }
        }

        public bool CanReceive(Movie movie, string destinationPath)
        {
            var root = _rootFolderService.GetBestRootFolderPath(destinationPath);

            // The saved file can be from the removed movie, and an old file below the mount can have the same name.
            if (_lastFoundFiles.TryGetValue(root, out var lastFoundFile) && destinationPath.IsParentPath(lastFoundFile))
            {
                _lastFoundFiles.TryRemove(root, out _);
            }

            return _versionFiles.FolderExists(root) && FindKnownFiles(root, movie.Id) != KnownFiles.Missing;
        }

        private KnownFiles FindKnownFiles(string root, int movieId)
        {
            if (_lastFoundFiles.TryGetValue(root, out var lastFoundFile) && _versionFiles.EntryExists(lastFoundFile))
            {
                return KnownFiles.Found;
            }

            var moviePaths = _movieRepository.AllMoviePaths().Where(m => root.IsParentPath(m.Value)).ToDictionary(m => m.Key, m => m.Value);

            var files = _mediaFileRepository.All().Select(f => (f.MovieId, f.RelativePath))
                .Concat(_multifileFileRepository.All().Select(f => (MovieId: f.OwnerId, f.RelativePath)))
                .Where(f => moviePaths.ContainsKey(f.MovieId))
                .Select(f => (f.MovieId, Path: Path.Combine(moviePaths[f.MovieId], f.RelativePath)))
                .ToList();

            var found = files.FirstOrDefault(f => _versionFiles.EntryExists(f.Path));

            if (found.Path != null)
            {
                _lastFoundFiles[root] = found.Path;
                return KnownFiles.Found;
            }

            if (files.Count == 0)
            {
                return KnownFiles.None;
            }

            return files.All(f => f.MovieId == movieId) ? KnownFiles.OnlyMissingOfThisMovie : KnownFiles.Missing;
        }
    }
}
