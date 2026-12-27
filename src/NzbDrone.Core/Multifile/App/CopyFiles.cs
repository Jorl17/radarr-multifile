using System.Collections.Generic;
using System.Linq;
using NzbDrone.Core.MediaFiles;
using NzbDrone.Core.Movies;
using NzbDrone.Core.Multifile.Files;
using NzbDrone.Core.Multifile.Storage;

namespace NzbDrone.Core.Multifile.Copies
{
    public class CopyFiles : ICopyFiles
    {
        private readonly IMediaFileRepository _mediaFileRepository;
        private readonly IMultifileFileRepository _multifileFileRepository;
        private readonly IMovieRepository _movieRepository;

        public CopyFiles(IMediaFileRepository mediaFileRepository, IMultifileFileRepository multifileFileRepository, IMovieRepository movieRepository)
        {
            _mediaFileRepository = mediaFileRepository;
            _multifileFileRepository = multifileFileRepository;
            _movieRepository = movieRepository;
        }

        public List<CopyFile> GetAll()
        {
            var movieFiles = _mediaFileRepository.All().ToList();
            var movieFilesByMovie = movieFiles.ToLookup(f => f.MovieId);
            var storedFiles = _multifileFileRepository.All().ToList();
            var movieFilesWithRow = new HashSet<int>();
            var files = new List<CopyFile>();

            foreach (var storedFile in storedFiles)
            {
                var movieFile = movieFilesByMovie[storedFile.OwnerId]
                    .FirstOrDefault(f => RelativePaths.AreSame(f.RelativePath, storedFile.RelativePath) && f.Size == storedFile.Size);

                if (movieFile != null)
                {
                    movieFilesWithRow.Add(movieFile.Id);
                }

                files.Add(new CopyFile
                {
                    OwnerId = storedFile.OwnerId,
                    RelativePath = storedFile.RelativePath,
                    RowId = storedFile.Id,
                    IsMarked = storedFile.Replaceable,
                    SetCopyId = storedFile.CopyId,
                    MediaInfo = movieFile == null ? storedFile.MediaInfo : movieFile.MediaInfo,
                    ItemKeys = GetItemKeys(storedFile.OwnerId)
                });
            }

            files.AddRange(movieFiles.Where(f => !movieFilesWithRow.Contains(f.Id)).Select(f => new CopyFile
            {
                OwnerId = f.MovieId,
                RelativePath = f.RelativePath,
                MediaInfo = f.MediaInfo,
                ItemKeys = GetItemKeys(f.MovieId)
            }));

            return files;
        }

        public string GetTitle(int ownerId)
        {
            return _movieRepository.Find(ownerId)?.Title;
        }

        private static HashSet<string> GetItemKeys(int movieId)
        {
            return new HashSet<string> { movieId.ToString() };
        }
    }
}
