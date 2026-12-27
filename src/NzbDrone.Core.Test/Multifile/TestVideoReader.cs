using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NzbDrone.Core.MediaFiles.MediaInfo;

namespace NzbDrone.Core.Test.Multifile
{
    /// <summary>Reads the picture size from the first characters of a test file.</summary>
    public class TestVideoReader : IVideoFileInfoReader
    {
        public MediaInfoModel GetMediaInfo(string filename)
        {
            var size = File.ReadAllText(filename).Split('|').First().Split('x');

            if (size.Length != 2 || !int.TryParse(size[0], out var width) || !int.TryParse(size[1], out var height) || width == 0)
            {
                return null;
            }

            return new MediaInfoModel
            {
                SchemaRevision = VideoFileInfoReader.CURRENT_MEDIA_INFO_SCHEMA_REVISION,
                Width = width,
                Height = height,
                VideoFormat = "h264",
                AudioStreams = new List<MediaInfoAudioStreamModel> { new() { Language = "eng", Format = "aac", Channels = 2 } },
                SubtitleStreams = new List<MediaInfoSubtitleStreamModel>(),
                RunTime = TimeSpan.FromHours(2)
            };
        }

        /// <summary>The name of a file that is as short as a sample contains the word Short.</summary>
        public TimeSpan? GetRunTime(string filename)
        {
            return Path.GetFileName(filename).Contains(".Short.") ? TimeSpan.FromMinutes(1) : TimeSpan.FromHours(2);
        }
    }
}
