using System.Collections.Generic;
using System.IO;
using NzbDrone.Core.Languages;
using NzbDrone.Core.MediaFiles;
using NzbDrone.Core.Movies;
using NzbDrone.Core.Multifile.Storage;

namespace NzbDrone.Core.Multifile.Movies
{
    public static class MovieFileMapper
    {
        public static MultifileFile ToStoredFile(MovieFile movieFile, bool replaceable)
        {
            return new MultifileFile
            {
                OwnerId = movieFile.MovieId,
                RelativePath = movieFile.RelativePath,
                Size = movieFile.Size,
                Replaceable = replaceable,
                Quality = movieFile.Quality,
                MediaInfo = movieFile.MediaInfo,
                Languages = movieFile.Languages ?? new List<Language>(),
                ReleaseGroup = movieFile.ReleaseGroup,
                SceneName = movieFile.SceneName,
                Edition = movieFile.Edition,
                IndexerFlags = movieFile.IndexerFlags,
                OriginalFilePath = movieFile.OriginalFilePath,
                DateAdded = movieFile.DateAdded
            };
        }

        public static MovieFile ToMovieFile(MultifileFile storedFile, Movie movie)
        {
            return new MovieFile
            {
                MovieId = storedFile.OwnerId,
                Movie = movie,
                RelativePath = storedFile.RelativePath,
                Path = Path.Combine(movie.Path, storedFile.RelativePath),
                Size = storedFile.Size,
                Quality = storedFile.Quality,
                MediaInfo = storedFile.MediaInfo,
                Languages = storedFile.Languages,
                ReleaseGroup = storedFile.ReleaseGroup,
                SceneName = storedFile.SceneName,
                Edition = storedFile.Edition,
                IndexerFlags = storedFile.IndexerFlags,
                OriginalFilePath = storedFile.OriginalFilePath,
                DateAdded = storedFile.DateAdded
            };
        }
    }
}
