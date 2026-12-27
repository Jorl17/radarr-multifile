using System.Collections.Generic;
using NzbDrone.Core.Multifile.Movies;

namespace NzbDrone.Core.MediaFiles
{
    public class MovieFileMoveResult
    {
        public MovieFileMoveResult()
        {
            OldFiles = new List<DeletedMovieFile>();
        }

        public MovieFile MovieFile { get; set; }
        public List<DeletedMovieFile> OldFiles { get; set; }
        public MovieVersionImport VersionImport { get; set; }
    }
}
