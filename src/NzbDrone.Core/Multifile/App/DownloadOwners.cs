using System.Collections.Generic;
using System.IO;
using System.Linq;
using NzbDrone.Core.MediaFiles.MovieImport;
using NzbDrone.Core.Movies;
using NzbDrone.Core.Multifile.Movies;

namespace NzbDrone.Core.Multifile.Downloads
{
    public class DownloadOwners : IDownloadOwners
    {
        private readonly IMovieRepository _movieRepository;
        private readonly IMovieVersionReader _versionReader;
        private readonly IDetectSample _detectSample;

        public DownloadOwners(IMovieRepository movieRepository, IMovieVersionReader versionReader, IDetectSample detectSample)
        {
            _movieRepository = movieRepository;
            _versionReader = versionReader;
            _detectSample = detectSample;
        }

        public List<string> GetPaths(OwnerHistory import, long size)
        {
            var movie = _movieRepository.Find(import.MovieId);

            if (movie == null)
            {
                return new List<string>();
            }

            return _versionReader.GetVersions(movie)
                .Where(v => v.Size == size)
                .Select(v => Path.Combine(movie.Path, v.RelativePath))
                .ToList();
        }

        public bool IsSample(OwnerHistory import, string path)
        {
            var movie = _movieRepository.Find(import.MovieId);

            return movie != null && _detectSample.IsSample(movie.MovieMetadata, path) == DetectSampleResult.Sample;
        }
    }
}
