using System.Collections.Generic;
using System.Linq;
using NzbDrone.Core.MediaFiles.MovieImport;
using NzbDrone.Core.Multifile.Downloads;

namespace NzbDrone.Core.Multifile.Movies
{
    public static class ImportedDownloadFolder
    {
        /// <summary>Return whether nothing in the folder is needed any more after an import with these results.</summary>
        public static bool CanDelete(string folder, IEnumerable<ImportResult> results)
        {
            return DownloadFolder.HasOnlySamples(folder, results.Where(IsSample).Select(r => r.ImportDecision.LocalMovie.Path));
        }

        private static bool IsSample(ImportResult result)
        {
            var rejections = result.ImportDecision.Rejections.ToList();

            return rejections.Any() && rejections.All(r => r.Reason == ImportRejectionReason.Sample);
        }
    }
}
