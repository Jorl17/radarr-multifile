using System.Collections.Generic;
using System.Linq;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using NzbDrone.Common.EnvironmentInfo;
using NzbDrone.Common.Extensions;
using NzbDrone.Core.Movies;
using NzbDrone.Core.Multifile.Files;
using NzbDrone.Core.Multifile.Movies;
using NzbDrone.Core.Multifile.Storage;
using Radarr.Http;
using Radarr.Http.REST;

namespace Radarr.Api.V3.Multifile
{
    public class MultifileStatusResource
    {
        public FirstScanResource FirstScan { get; set; }
        public bool RecycleBinSet { get; set; }
        public List<BlockedOwnerResource> BlockedOwners { get; set; }
        public List<VanishedFileResource> VanishedFiles { get; set; }
        public List<WarningResource> Warnings { get; set; }
        public string Version { get; set; }
        public string ModifiedBuild { get; set; }
    }

    public class FirstScanResource
    {
        public bool Running { get; set; }
        public int Done { get; set; }
        public int Total { get; set; }
    }

    /// <summary>A movie for which we refuse automatic grabs or every import.</summary>
    public class BlockedOwnerResource
    {
        public int MovieId { get; set; }
        public string Title { get; set; }
        public string Reason { get; set; }
    }

    public class VanishedFileResource
    {
        public int MovieId { get; set; }
        public string Title { get; set; }
        public string RelativePath { get; set; }
    }

    /// <summary>An interrupted import that we closed because files were changed in the meantime.</summary>
    public class WarningResource
    {
        public int Id { get; set; }
        public int MovieId { get; set; }
        public string Title { get; set; }
        public string Message { get; set; }
    }

    public class KeepAllResource
    {
        /// <summary>The number of files that were replaceable before.</summary>
        public int Changed { get; set; }
    }

    public class PrepareForOfficialResource
    {
        public List<string> Changes { get; set; }
        public List<string> ExtraFiles { get; set; }
        public bool RecycleBinSet { get; set; }
    }

    [V3ApiController("multifile")]
    public class MultifileStatusController : Controller
    {
        private readonly IMovieService _movieService;
        private readonly IFirstScan _firstScan;
        private readonly IRecycleBinPaths _recycleBinPaths;
        private readonly IMovieReconciler _reconciler;
        private readonly IMultifileStateRepository _stateRepository;
        private readonly IMovieVersionEditor _versionEditor;
        private readonly IPrepareForOfficialService _prepareForOfficialService;

        public MultifileStatusController(IMovieService movieService,
                                         IFirstScan firstScan,
                                         IRecycleBinPaths recycleBinPaths,
                                         IMovieReconciler reconciler,
                                         IMultifileStateRepository stateRepository,
                                         IMovieVersionEditor versionEditor,
                                         IPrepareForOfficialService prepareForOfficialService)
        {
            _movieService = movieService;
            _firstScan = firstScan;
            _recycleBinPaths = recycleBinPaths;
            _reconciler = reconciler;
            _stateRepository = stateRepository;
            _versionEditor = versionEditor;
            _prepareForOfficialService = prepareForOfficialService;
        }

        [HttpGet("status")]
        [Produces("application/json")]
        public Ok<MultifileStatusResource> GetStatus()
        {
            var state = _firstScan.GetState();
            var movieIds = _movieService.AllMoviePaths().Keys.ToList();
            var vanishedFiles = _stateRepository.GetAllVanishedFiles();
            var openImports = _reconciler.GetBlockedMovieIds();
            var skipped = state is { HasFinished: true } ? state.SkippedOwnerIds.ToList() : new List<int>();
            var waiting = vanishedFiles.Where(f => f.File.BlocksAutomatic).Select(f => f.OwnerId).Distinct().ToList();
            var warnings = _stateRepository.GetWarnings();
            var listedIds = vanishedFiles.Select(f => f.OwnerId).Concat(openImports).Concat(skipped).Concat(warnings.Select(w => w.OwnerId)).Distinct();
            var movies = _movieService.GetMovies(listedIds.Intersect(movieIds).ToList()).ToDictionary(m => m.Id);

            return TypedResults.Ok(new MultifileStatusResource
            {
                FirstScan = GetFirstScan(state, movieIds),
                RecycleBinSet = _recycleBinPaths.Find() != null,
                BlockedOwners = Block(movies, openImports, "An earlier import is not finished or a disk is missing. Check that the disk of the movie and the recycle bin are mounted, then scan the movie")
                    .Concat(Block(movies, skipped, "The folder could not be scanned, so automatic grabs wait. Check the disk, then scan the movie"))
                    .Concat(Block(movies, waiting, "A file disappeared from the disk, so automatic grabs wait. Restore the file, pick a release or remove the entry"))
                    .ToList(),
                VanishedFiles = vanishedFiles.Where(f => movies.ContainsKey(f.OwnerId)).Select(f => new VanishedFileResource
                {
                    MovieId = f.OwnerId,
                    Title = movies[f.OwnerId].Title,
                    RelativePath = f.File.RelativePath
                }).ToList(),
                Warnings = warnings.Select(w => new WarningResource
                {
                    Id = w.Id,
                    MovieId = w.OwnerId,
                    Title = movies.GetValueOrDefault(w.OwnerId)?.Title,
                    Message = w.Value
                }).ToList(),
                Version = BuildInfo.Version.ToString(),
                ModifiedBuild = NzbDrone.Common.EnvironmentInfo.ModifiedBuild.Name
            });
        }

        [HttpPost("actions/keep-all")]
        [Produces("application/json")]
        public Ok<KeepAllResource> KeepAll()
        {
            return TypedResults.Ok(new KeepAllResource { Changed = _versionEditor.KeepAll() });
        }

        [HttpPost("actions/prepare-for-official")]
        [Produces("application/json")]
        public Ok<PrepareForOfficialResource> PrepareForOfficial()
        {
            var result = _prepareForOfficialService.Prepare();

            return TypedResults.Ok(new PrepareForOfficialResource
            {
                Changes = result.Changes,
                ExtraFiles = result.ExtraFiles,
                RecycleBinSet = true
            });
        }

        /// <summary>Remove the entry of a missing file, so automatic grabs for the movie can continue.</summary>
        [HttpDelete("vanished")]
        public Ok DeleteVanishedFile([FromQuery] int movieId, [FromQuery] string relativePath)
        {
            if (relativePath.IsNullOrWhiteSpace())
            {
                throw new BadRequestException("relativePath must be provided");
            }

            _versionEditor.RemoveVanishedFile(movieId, relativePath);

            return TypedResults.Ok();
        }

        [HttpDelete("warning/{id:int}")]
        public Ok DeleteWarning(int id)
        {
            _stateRepository.DeleteWarning(id);

            return TypedResults.Ok();
        }

        private static FirstScanResource GetFirstScan(FirstScanState state, List<int> movieIds)
        {
            return new FirstScanResource
            {
                Running = state is { HasFinished: false },
                Done = state == null ? movieIds.Count : movieIds.Count(id => (state.HasFinished || id <= state.LastOwnerId) && !state.SkippedOwnerIds.Contains(id)),
                Total = movieIds.Count
            };
        }

        private static IEnumerable<BlockedOwnerResource> Block(Dictionary<int, Movie> movies, List<int> movieIds, string reason)
        {
            return movieIds.Where(movies.ContainsKey).Select(id => new BlockedOwnerResource { MovieId = id, Title = movies[id].Title, Reason = reason });
        }
    }
}
