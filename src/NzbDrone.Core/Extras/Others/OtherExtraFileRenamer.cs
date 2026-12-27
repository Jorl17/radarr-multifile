using NLog;
using NzbDrone.Common.Disk;
using NzbDrone.Common.Extensions;
using NzbDrone.Core.Movies;

namespace NzbDrone.Core.Extras.Others
{
    public interface IOtherExtraFileRenamer
    {
        void RenameOtherExtraFile(Movie movie, string path);
    }

    public class OtherExtraFileRenamer : IOtherExtraFileRenamer
    {
        private readonly Logger _logger;
        private readonly IDiskProvider _diskProvider;
        private readonly IOtherExtraFileService _otherExtraFileService;

        public OtherExtraFileRenamer(IOtherExtraFileService otherExtraFileService,
                                     IDiskProvider diskProvider,
                                     Logger logger)
        {
            _logger = logger;
            _diskProvider = diskProvider;
            _otherExtraFileService = otherExtraFileService;
        }

        public void RenameOtherExtraFile(Movie movie, string path)
        {
            if (!_diskProvider.FileExists(path))
            {
                return;
            }

            var relativePath = movie.Path.GetRelativePath(path);
            var otherExtraFile = _otherExtraFileService.FindByPath(movie.Id, relativePath);

            if (otherExtraFile != null)
            {
                var suffix = "-orig";

                while (_diskProvider.FileExists(path + suffix))
                {
                    suffix += "-orig";
                }

                // Rename the file to .*-orig
                _diskProvider.MoveFile(path, path + suffix);
                otherExtraFile.RelativePath = relativePath + suffix;
                otherExtraFile.Extension += suffix;
                _otherExtraFileService.Upsert(otherExtraFile);
            }
        }
    }
}
