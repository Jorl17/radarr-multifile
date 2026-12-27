using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NLog;
using NzbDrone.Common.Extensions;
using NzbDrone.Common.Multifile;
using NzbDrone.Core.MediaFiles;
using NzbDrone.Core.Movies;
using NzbDrone.Core.Multifile.Files;
using NzbDrone.Core.Multifile.Storage;

namespace NzbDrone.Core.Multifile.Movies
{
    /// <summary>Decides whether an automatic action can delete the complete folder of a movie.</summary>
    public interface IMovieFileProtection
    {
        /// <summary>
        /// Return true when the files must stay, and log the reason. The result is
        /// false only when every video in the folder is replaceable and a recycle bin
        /// is available. Any doubt or error means true.
        /// </summary>
        bool MustKeepFiles(Movie movie);

        /// <summary>
        /// Return whether a video in the folder was added, changed or removed after
        /// MustKeepFiles returned false. The result is false for a movie that we never checked.
        /// </summary>
        bool HasChanged(Movie movie);
    }

    public class MovieFileProtection : IMovieFileProtection
    {
        private readonly IMovieVersionReader _versionReader;
        private readonly IMovieLibraryFolders _libraryFolders;
        private readonly IFirstScan _firstScan;
        private readonly IMultifileStateRepository _stateRepository;
        private readonly IRecycleBinPaths _recycleBinPaths;
        private readonly IVersionFiles _versionFiles;
        private readonly IFileIdentityReader _identityReader;
        private readonly IOwnerLocks _ownerLocks;
        private readonly Logger _logger;
        private readonly ConcurrentDictionary<int, HashSet<(string Path, FileIdentity Identity)>> _checkedVideos = new();

        public MovieFileProtection(IMovieVersionReader versionReader,
                                   IMovieLibraryFolders libraryFolders,
                                   IFirstScan firstScan,
                                   IMultifileStateRepository stateRepository,
                                   IRecycleBinPaths recycleBinPaths,
                                   IVersionFiles versionFiles,
                                   IFileIdentityReader identityReader,
                                   IOwnerLocks ownerLocks,
                                   Logger logger)
        {
            _versionReader = versionReader;
            _libraryFolders = libraryFolders;
            _firstScan = firstScan;
            _stateRepository = stateRepository;
            _recycleBinPaths = recycleBinPaths;
            _versionFiles = versionFiles;
            _identityReader = identityReader;
            _ownerLocks = ownerLocks;
            _logger = logger;
        }

        public bool MustKeepFiles(Movie movie)
        {
            try
            {
                using var ownerLock = _ownerLocks.TryEnter(movie.Id, TimeSpan.Zero);
                var videos = GetVideos(movie);
                var reason = ownerLock == null ? "an import or scan is running" : FindReason(movie, videos);

                if (reason == null)
                {
                    _checkedVideos[movie.Id] = videos;
                    return false;
                }

                _logger.Info("Keeping the files of {0}, because {1}", movie, reason);
            }
            catch (Exception e)
            {
                _logger.Warn(e, "Keeping the files of {0}, because we cannot check them", movie);
            }

            return true;
        }

        public bool HasChanged(Movie movie)
        {
            return _checkedVideos.TryRemove(movie.Id, out var checkedVideos) && !checkedVideos.SetEquals(GetVideos(movie));
        }

        /// <summary>This throws when a folder cannot be read. The official disk provider skips such a folder.</summary>
        private HashSet<(string Path, FileIdentity Identity)> GetVideos(Movie movie)
        {
            if (!_versionFiles.FolderExists(movie.Path))
            {
                return new HashSet<(string Path, FileIdentity Identity)>();
            }

            return Directory.GetFiles(movie.Path, "*", SearchOption.AllDirectories)
                .Where(path => MediaFileExtensions.Extensions.Contains(Path.GetExtension(path)))
                .Select(path => (path, _identityReader.Read(path)))
                .ToHashSet();
        }

        private string FindReason(Movie movie, HashSet<(string Path, FileIdentity Identity)> videos)
        {
            if (_firstScan.BlocksAutomaticGrab(movie.Id))
            {
                return "the first scan has not finished";
            }

            _libraryFolders.EnsureAvailable(movie);

            if (!_versionFiles.FolderExists(movie.Path))
            {
                return "the folder does not exist";
            }

            // The folder also contains a new file or a closed record that a person has to check.
            if (_versionFiles.FolderExists(Path.Combine(movie.Path, ReplacementRecordStore.FolderName)))
            {
                return "an import is not finished";
            }

            if (_stateRepository.GetVanishedFiles(movie.Id).Any())
            {
                return "a file is missing";
            }

            if (_recycleBinPaths.Find() == null)
            {
                return "no recycle bin is available";
            }

            var versions = _versionReader.GetVersions(movie);
            var keptVersion = versions.FirstOrDefault(v => !v.IsReplaceable);

            if (keptVersion != null)
            {
                return $"'{keptVersion.RelativePath}' is kept";
            }

            var unknownVideo = videos.Select(video => movie.Path.GetRelativePath(video.Path))
                .FirstOrDefault(path => !versions.Any(v => RelativePaths.AreSame(v.RelativePath, path)));

            return unknownVideo == null ? null : $"'{unknownVideo}' is not in the library";
        }
    }
}
