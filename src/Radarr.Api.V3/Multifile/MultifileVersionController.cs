using System.Collections.Generic;
using System.Linq;
using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using NzbDrone.Common.Disk;
using NzbDrone.Core.CustomFormats;
using NzbDrone.Core.Exceptions;
using NzbDrone.Core.MediaFiles;
using NzbDrone.Core.Movies;
using NzbDrone.Core.Multifile.Copies;
using NzbDrone.Core.Multifile.Files;
using NzbDrone.Core.Multifile.Movies;
using NzbDrone.Core.Multifile.Storage;
using Radarr.Http;
using BadRequestException = Radarr.Http.REST.BadRequestException;

namespace Radarr.Api.V3.Multifile
{
    [V3ApiController("multifile")]
    public class MultifileVersionController : Controller
    {
        private readonly IMovieService _movieService;
        private readonly IMediaFileRepository _mediaFileRepository;
        private readonly IDeleteMediaFiles _mediaFileDeletionService;
        private readonly IMultifileFileRepository _multifileFileRepository;
        private readonly IMovieVersionReader _versionReader;
        private readonly IMovieVersionEditor _versionEditor;
        private readonly ICustomFormatCalculationService _formatCalculator;
        private readonly IDiskProvider _diskProvider;
        private readonly ICopyListService _copyListService;

        public MultifileVersionController(IMovieService movieService,
                                          IMediaFileRepository mediaFileRepository,
                                          IDeleteMediaFiles mediaFileDeletionService,
                                          IMultifileFileRepository multifileFileRepository,
                                          IMovieVersionReader versionReader,
                                          IMovieVersionEditor versionEditor,
                                          ICustomFormatCalculationService formatCalculator,
                                          IDiskProvider diskProvider,
                                          ICopyListService copyListService)
        {
            _movieService = movieService;
            _mediaFileRepository = mediaFileRepository;
            _mediaFileDeletionService = mediaFileDeletionService;
            _multifileFileRepository = multifileFileRepository;
            _versionReader = versionReader;
            _versionEditor = versionEditor;
            _formatCalculator = formatCalculator;
            _diskProvider = diskProvider;
            _copyListService = copyListService;
        }

        [HttpGet("version")]
        [Produces("application/json")]
        public Ok<List<MovieVersionResource>> GetVersions([FromQuery] int movieId)
        {
            return TypedResults.Ok(GetResources(_movieService.GetMovie(movieId)));
        }

        /// <summary>Return every movie with more than one file.</summary>
        [HttpGet("overview")]
        [Produces("application/json")]
        public Ok<List<MovieOverviewResource>> GetOverview()
        {
            var movieIds = _multifileFileRepository.All().Select(f => f.OwnerId).Distinct().ToList();

            var overview = _movieService.GetMovies(movieIds)
                .Select(movie => new MovieOverviewResource
                {
                    MovieId = movie.Id,
                    Title = movie.Title,
                    Year = movie.Year,
                    Versions = GetResources(movie)
                })
                .Where(m => m.Versions.Count > 1)
                .OrderBy(m => m.Title)
                .ToList();

            return TypedResults.Ok(overview);
        }

        [HttpPut("version/{id}/keep")]
        [Consumes("application/json")]
        [Produces("application/json")]
        public Ok<MovieVersionResource> SetKeep(string id, [FromBody] KeepResource resource)
        {
            if (resource?.Keep == null)
            {
                throw new BadRequestException("keep must be true or false");
            }

            var (movie, version) = Find(id);

            _versionEditor.SetKeep(movie.Id, version.RelativePath, resource.Keep.Value, resource.Size ?? version.Size);

            return GetVersion(movie.Id, version.RelativePath);
        }

        [HttpPut("version/{id}/copy")]
        [Consumes("application/json")]
        [Produces("application/json")]
        public Ok<MovieVersionResource> SetCopy(string id, [FromBody] CopyChangeResource resource)
        {
            if (resource == null)
            {
                throw new BadRequestException("Request body can't be empty");
            }

            var (movie, version) = Find(id);

            _versionEditor.SetCopy(movie.Id, version.RelativePath, resource.CopyId);

            return GetVersion(movie.Id, version.RelativePath);
        }

        [HttpDelete("version/{id}")]
        public Ok DeleteVersion(string id)
        {
            var (movie, version) = Find(id);

            if (version.IsMain)
            {
                _mediaFileDeletionService.DeleteMovieFile(movie, version.OfficialFile);
            }
            else
            {
                _versionEditor.Delete(movie.Id, version);
            }

            return TypedResults.Ok();
        }

        private Ok<MovieVersionResource> GetVersion(int movieId, string relativePath)
        {
            var movie = _movieService.GetMovie(movieId);
            var version = _versionReader.GetVersions(movie).First(v => RelativePaths.AreSame(v.RelativePath, relativePath));

            return TypedResults.Ok(version.ToResource(movie, _formatCalculator, _diskProvider));
        }

        private List<MovieVersionResource> GetResources(Movie movie)
        {
            var copies = _copyListService.Get();

            return _versionReader.GetVersions(movie)
                .OrderByDescending(v => copies.Find(v.CopyId)?.Start)
                .ThenByDescending(v => PictureSizes.GetPixels(v.OfficialFile?.MediaInfo ?? v.StoredFile?.MediaInfo))
                .ThenBy(v => v.RelativePath)
                .Select(v => v.ToResource(movie, _formatCalculator, _diskProvider))
                .ToList();
        }

        private (Movie Movie, MovieVersion Version) Find(string id)
        {
            if (!MovieVersionResourceMapper.TryParseId(id, out var isMain, out var number))
            {
                throw new BadRequestException($"'{id}' is not a valid version id");
            }

            var movieId = isMain ? _mediaFileRepository.Find(number)?.MovieId : _multifileFileRepository.Find(number)?.OwnerId;
            var movie = movieId.HasValue ? _movieService.GetMovie(movieId.Value) : null;
            var version = movie == null ? null : _versionReader.GetVersions(movie).FirstOrDefault(v => MovieVersionResourceMapper.GetId(v) == id);

            if (version == null)
            {
                throw new NzbDroneClientException(HttpStatusCode.NotFound, "This file is not in the library any more. Reload the page");
            }

            return (movie, version);
        }
    }
}
