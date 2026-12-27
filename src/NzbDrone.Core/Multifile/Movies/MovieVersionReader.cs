using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NzbDrone.Common.Extensions;
using NzbDrone.Core.MediaFiles;
using NzbDrone.Core.Movies;
using NzbDrone.Core.Multifile.Copies;
using NzbDrone.Core.Multifile.Files;
using NzbDrone.Core.Multifile.Storage;

namespace NzbDrone.Core.Multifile.Movies
{
    public interface IMovieVersionReader
    {
        /// <summary>Return the main file and the extra versions of a movie.</summary>
        List<MovieVersion> GetVersions(Movie movie);

        /// <summary>
        /// Return the relative paths of the videos in the folder that a scan would
        /// import and that have no row in either table.
        /// </summary>
        List<string> GetUnknownVideos(Movie movie, List<MovieVersion> versions);

        /// <summary>
        /// Return the relative path of every video that uses a name in the folder:
        /// the files on disk, the stored files and the vanished ones.
        /// </summary>
        List<string> GetNamedVideos(Movie movie);
    }

    public class MovieVersionReader : IMovieVersionReader
    {
        private readonly IMediaFileRepository _mediaFileRepository;
        private readonly IMultifileFileRepository _multifileFileRepository;
        private readonly IMultifileStateRepository _stateRepository;
        private readonly Lazy<IDiskScanService> _diskScanService;
        private readonly IVersionFiles _versionFiles;
        private readonly ICopyRepository _copyRepository;

        public MovieVersionReader(IMediaFileRepository mediaFileRepository,
                                  IMultifileFileRepository multifileFileRepository,
                                  IMultifileStateRepository stateRepository,
                                  Lazy<IDiskScanService> diskScanService,
                                  IVersionFiles versionFiles,
                                  ICopyRepository copyRepository)
        {
            _mediaFileRepository = mediaFileRepository;
            _multifileFileRepository = multifileFileRepository;
            _stateRepository = stateRepository;
            _diskScanService = diskScanService;
            _versionFiles = versionFiles;
            _copyRepository = copyRepository;
        }

        public List<MovieVersion> GetVersions(Movie movie)
        {
            var officialFiles = _mediaFileRepository.GetFilesByMovie(movie.Id);
            var storedFiles = _multifileFileRepository.GetByOwner(movie.Id);
            var copies = _copyRepository.GetList();

            var mainVersions = officialFiles.Select(officialFile => CreateVersion(movie, officialFile, storedFiles, copies)).ToList();

            var extraVersions = storedFiles
                .Where(s => !officialFiles.Any(o => RelativePaths.AreSame(o.RelativePath, s.RelativePath)))
                .Select(storedFile => CreateVersion(movie, storedFile, storedFiles, copies));

            return mainVersions.Concat(extraVersions).ToList();
        }

        public List<string> GetUnknownVideos(Movie movie, List<MovieVersion> versions)
        {
            if (!_versionFiles.FolderExists(movie.Path))
            {
                return new List<string>();
            }

            var videos = _diskScanService.Value.FilterPaths(movie.Path, _diskScanService.Value.GetVideoFiles(movie.Path));

            return videos.Select(movie.Path.GetRelativePath)
                .Where(path => !versions.Any(v => RelativePaths.AreSame(v.RelativePath, path)))
                .ToList();
        }

        public List<string> GetNamedVideos(Movie movie)
        {
            var videosOnDisk = _versionFiles.FolderExists(movie.Path)
                ? _diskScanService.Value.GetVideoFiles(movie.Path).Select(movie.Path.GetRelativePath)
                : Enumerable.Empty<string>();

            return videosOnDisk
                .Where(path => !path.StartsWith(ReplacementRecordStore.FolderName + Path.DirectorySeparatorChar))
                .Concat(_mediaFileRepository.GetFilesByMovie(movie.Id).Select(f => f.RelativePath))
                .Concat(_multifileFileRepository.GetByOwner(movie.Id).Select(f => f.RelativePath))
                .Concat(_stateRepository.GetVanishedFiles(movie.Id).Values.Select(f => f.RelativePath))
                .Distinct()
                .ToList();
        }

        private MovieVersion CreateVersion(Movie movie, MovieFile officialFile, List<MultifileFile> storedFiles, CopyList copies)
        {
            var samePath = storedFiles.Where(s => RelativePaths.AreSame(s.RelativePath, officialFile.RelativePath)).ToList();
            var storedFile = samePath.FirstOrDefault(s => s.Size == officialFile.Size);
            var copyId = copies.GetCopyId(storedFile?.CopyId, officialFile.MediaInfo);

            return new MovieVersion
            {
                RelativePath = officialFile.RelativePath,
                Items = new HashSet<int> { movie.Id },
                CopyId = copyId,
                IsMain = true,
                IsMarked = storedFile is { Replaceable: true },
                IsReplaceable = copyId != null && storedFile is { Replaceable: true } && samePath.Count == 1 && IsOnDisk(movie, storedFile),
                Size = officialFile.Size,
                OfficialFile = officialFile,
                StoredFile = storedFile
            };
        }

        private MovieVersion CreateVersion(Movie movie, MultifileFile storedFile, List<MultifileFile> storedFiles, CopyList copies)
        {
            var isOnlyRow = storedFiles.Count(s => RelativePaths.AreSame(s.RelativePath, storedFile.RelativePath)) == 1;
            var copyId = copies.GetCopyId(storedFile.CopyId, storedFile.MediaInfo);

            return new MovieVersion
            {
                RelativePath = storedFile.RelativePath,
                Items = new HashSet<int> { movie.Id },
                CopyId = copyId,
                IsMain = false,
                IsMarked = storedFile.Replaceable,
                IsReplaceable = copyId != null && storedFile.Replaceable && isOnlyRow && IsOnDisk(movie, storedFile),
                Size = storedFile.Size,
                StoredFile = storedFile
            };
        }

        private bool IsOnDisk(Movie movie, MultifileFile storedFile)
        {
            return _versionFiles.HasSize(Path.Combine(movie.Path, storedFile.RelativePath), storedFile.Size);
        }
    }
}
