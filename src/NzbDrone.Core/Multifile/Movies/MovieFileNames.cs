using System;
using System.IO;
using System.Linq;
using NzbDrone.Common.Extensions;
using NzbDrone.Core.MediaFiles;
using NzbDrone.Core.Movies;
using NzbDrone.Core.Multifile.Decisions;
using NzbDrone.Core.Multifile.Files;

namespace NzbDrone.Core.Multifile.Movies
{
    public interface IMovieFileNames
    {
        /// <summary>
        /// Return another path for a file that is renamed, when another video of the
        /// movie uses the same name with any extension. Return null when the path is
        /// free.
        /// </summary>
        string FindOtherPath(Movie movie, MovieFile movieFile, string path);
    }

    public class MovieFileNames : IMovieFileNames
    {
        private readonly IMovieVersionReader _versionReader;
        private readonly IVersionFiles _versionFiles;

        public MovieFileNames(IMovieVersionReader versionReader, IVersionFiles versionFiles)
        {
            _versionReader = versionReader;
            _versionFiles = versionFiles;
        }

        public string FindOtherPath(Movie movie, MovieFile movieFile, string path)
        {
            var otherVideos = _versionReader.GetNamedVideos(movie)
                .Where(v => !RelativePaths.AreSame(v, movieFile.RelativePath))
                .Select(RelativePaths.WithoutExtension)
                .ToList();

            var currentPath = Path.Combine(movie.Path, movieFile.RelativePath);
            var freePath = FreeName.ForPath(path, candidate => IsFree(movie, candidate));

            return freePath == path ? null : freePath;

            bool IsFree(Movie owner, string candidate)
            {
                var name = RelativePaths.WithoutExtension(owner.Path.GetRelativePath(candidate));

                return !otherVideos.Any(v => RelativePaths.AreSame(v, name)) &&
                       (string.Equals(candidate, currentPath, StringComparison.OrdinalIgnoreCase) || !_versionFiles.EntryExists(candidate));
            }
        }
    }
}
