using NzbDrone.Core.MediaFiles;
using NzbDrone.Core.Multifile.Decisions;
using NzbDrone.Core.Multifile.Storage;

namespace NzbDrone.Core.Multifile.Movies
{
    /// <summary>A video file of a movie, with its rows in the official table and in ours.</summary>
    public class MovieVersion : ExistingVersion
    {
        public long Size { get; set; }

        /// <summary>The official row, or null for an extra version.</summary>
        public MovieFile OfficialFile { get; set; }

        /// <summary>Our row, or null for a kept main file.</summary>
        public MultifileFile StoredFile { get; set; }
    }
}
