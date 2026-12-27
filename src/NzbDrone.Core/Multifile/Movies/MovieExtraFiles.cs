using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NLog;
using NzbDrone.Core.Extras.Files;
using NzbDrone.Core.Extras.Metadata;
using NzbDrone.Core.Extras.Metadata.Files;
using NzbDrone.Core.Extras.Others;
using NzbDrone.Core.Extras.Subtitles;
using NzbDrone.Core.MediaFiles;
using NzbDrone.Core.Movies;
using NzbDrone.Core.Multifile.Decisions;
using NzbDrone.Core.Multifile.Files;

namespace NzbDrone.Core.Multifile.Movies
{
    public interface IMovieExtraFiles
    {
        /// <summary>
        /// Return the known subtitles, metadata and other extra files that belong to
        /// one of the videos. Call this while the videos are still in the folder.
        /// </summary>
        List<string> FindFor(Movie movie, List<string> videoPaths);

        /// <summary>
        /// Move extra files to the recycle bin and remove their rows. Without a
        /// recycle bin, or after a failed move, the files stay in the folder.
        /// </summary>
        void Recycle(Movie movie, List<string> extraPaths);

        /// <summary>
        /// Link each known extra file to the main file only when it belongs to it. In
        /// the official code, every extra file in the folder is linked to the main
        /// file, and linked files are renamed together with it.
        /// </summary>
        void CorrectLinks(int movieId);
    }

    public class MovieExtraFiles : IMovieExtraFiles
    {
        /// <summary>
        /// The file id of a subtitle or another extra file that does not belong to the
        /// main file. The column does not allow null, and with 0 the official code
        /// treats the file as one of the complete movie.
        /// </summary>
        public const int NoMainFile = -1;

        private readonly ISubtitleFileService _subtitleFileService;
        private readonly IMetadataFileService _metadataFileService;
        private readonly IOtherExtraFileService _otherExtraFileService;
        private readonly IMovieRepository _movieRepository;
        private readonly IMediaFileRepository _mediaFileRepository;
        private readonly IMovieVersionReader _versionReader;
        private readonly IRecycleBinPaths _recycleBinPaths;
        private readonly IVersionFiles _versionFiles;
        private readonly Logger _logger;

        public MovieExtraFiles(ISubtitleFileService subtitleFileService,
                               IMetadataFileService metadataFileService,
                               IOtherExtraFileService otherExtraFileService,
                               IMovieRepository movieRepository,
                               IMediaFileRepository mediaFileRepository,
                               IMovieVersionReader versionReader,
                               IRecycleBinPaths recycleBinPaths,
                               IVersionFiles versionFiles,
                               Logger logger)
        {
            _subtitleFileService = subtitleFileService;
            _metadataFileService = metadataFileService;
            _otherExtraFileService = otherExtraFileService;
            _movieRepository = movieRepository;
            _mediaFileRepository = mediaFileRepository;
            _versionReader = versionReader;
            _recycleBinPaths = recycleBinPaths;
            _versionFiles = versionFiles;
            _logger = logger;
        }

        public List<string> FindFor(Movie movie, List<string> videoPaths)
        {
            var allVideos = _versionReader.GetNamedVideos(movie);

            return GetKnownFiles(movie)
                .Where(extra =>
                {
                    var match = ExtraFileMatcher.Match(extra.RelativePath, allVideos);

                    return match.Kind == ExtraFileMatchKind.Video && videoPaths.Any(v => RelativePaths.AreSame(v, match.VideoPath));
                })
                .Select(extra => extra.RelativePath)
                .Distinct()
                .ToList();
        }

        public void Recycle(Movie movie, List<string> extraPaths)
        {
            if (extraPaths.Count == 0)
            {
                return;
            }

            var recycleBin = _recycleBinPaths.Find();

            if (recycleBin == null)
            {
                _logger.Info("Leaving {0} extra files in '{1}', because no recycle bin is available", extraPaths.Count, movie.Path);
                return;
            }

            foreach (var extraPath in extraPaths)
            {
                try
                {
                    Recycle(movie, recycleBin, extraPath);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    _logger.Warn(e, "Unable to move '{0}' to the recycle bin", extraPath);
                }
            }
        }

        public void CorrectLinks(int movieId)
        {
            var movie = _movieRepository.Get(movieId);

            CorrectLinks(_subtitleFileService, movie, _subtitleFileService.GetFilesByMovie(movieId));
            CorrectLinks(_otherExtraFileService, movie, _otherExtraFileService.GetFilesByMovie(movieId));
            CorrectLinks(_metadataFileService, movie, _metadataFileService.GetFilesByMovie(movieId).Where(f => f.Type == MetadataType.MovieMetadata).ToList());
        }

        private void CorrectLinks<TExtraFile>(IExtraFileService<TExtraFile> service, Movie movie, List<TExtraFile> extraFiles)
            where TExtraFile : ExtraFile, new()
        {
            if (extraFiles.Count == 0)
            {
                return;
            }

            var mainFile = movie.MovieFileId > 0 ? _mediaFileRepository.Find(movie.MovieFileId) : null;
            var allVideos = _versionReader.GetNamedVideos(movie);
            var changed = new List<TExtraFile>();

            // Housekeeping deletes metadata rows that have the same file id, except null.
            int? noLink = typeof(TExtraFile) == typeof(MetadataFile) ? null : NoMainFile;

            foreach (var extraFile in extraFiles)
            {
                var link = BelongsTo(extraFile, mainFile, allVideos) ? mainFile.Id : noLink;

                if (extraFile.MovieFileId != link)
                {
                    extraFile.MovieFileId = link;
                    changed.Add(extraFile);
                }
            }

            service.Upsert(changed);
        }

        private static bool BelongsTo(ExtraFile extraFile, MovieFile mainFile, List<string> allVideos)
        {
            if (mainFile == null)
            {
                return false;
            }

            var match = ExtraFileMatcher.Match(extraFile.RelativePath, allVideos);

            return match.Kind switch
            {
                ExtraFileMatchKind.Video => RelativePaths.AreSame(match.VideoPath, mainFile.RelativePath),

                // Metadata such as "movie.nfo" is not named after a video, and we
                // write it only for the main file.
                ExtraFileMatchKind.None => allVideos.Count == 1 || extraFile is MetadataFile,

                // We write metadata only for the main file, and without a link we write
                // it again at each scan. A subtitle can belong to the other video, so it
                // must not be renamed with the main file.
                ExtraFileMatchKind.Ambiguous => extraFile is MetadataFile && match.VideoPaths.Any(v => RelativePaths.AreSame(v, mainFile.RelativePath)),
                _ => throw new NotImplementedException($"Unknown match: {match.Kind}")
            };
        }

        private void Recycle(Movie movie, RecycleBin recycleBin, string extraPath)
        {
            var path = Path.Combine(movie.Path, extraPath);

            if (_versionFiles.EntryExists(path))
            {
                var recycleBinPath = _recycleBinPaths.GetFreePath(recycleBin, movie.Path, extraPath, Enumerable.Empty<string>());

                _versionFiles.RefreshDate(path);
                _versionFiles.Move(path, recycleBinPath);
            }

            DeleteRows(_subtitleFileService, movie, extraPath);
            DeleteRows(_metadataFileService, movie, extraPath);
            DeleteRows(_otherExtraFileService, movie, extraPath);
        }

        private IEnumerable<ExtraFile> GetKnownFiles(Movie movie)
        {
            return _subtitleFileService.GetFilesByMovie(movie.Id).Cast<ExtraFile>()
                .Concat(_metadataFileService.GetFilesByMovie(movie.Id))
                .Concat(_otherExtraFileService.GetFilesByMovie(movie.Id));
        }

        private static void DeleteRows<TExtraFile>(IExtraFileService<TExtraFile> service, Movie movie, string extraPath)
            where TExtraFile : ExtraFile, new()
        {
            var ids = service.GetFilesByMovie(movie.Id).Where(f => f.RelativePath == extraPath).Select(f => f.Id);

            service.DeleteMany(ids.ToList());
        }
    }
}
