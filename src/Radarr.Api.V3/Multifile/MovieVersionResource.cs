using System;
using System.Collections.Generic;
using NzbDrone.Common.Disk;
using NzbDrone.Core.CustomFormats;
using NzbDrone.Core.Languages;
using NzbDrone.Core.Movies;
using NzbDrone.Core.Multifile.Movies;
using NzbDrone.Core.Qualities;
using Radarr.Api.V3.CustomFormats;
using Radarr.Api.V3.MovieFiles;

namespace Radarr.Api.V3.Multifile
{
    public class MovieVersionResource
    {
        /// <summary>For example "main-12" with the id of the official movie file, or "extra-7" with the id in our table.</summary>
        public string Id { get; set; }

        public int MovieId { get; set; }
        public bool IsMain { get; set; }
        public string RelativePath { get; set; }
        public string Path { get; set; }
        public long Size { get; set; }
        public DateTime DateAdded { get; set; }

        /// <summary>Null when the copy is unknown.</summary>
        public int? CopyId { get; set; }

        public bool CopySetByUser { get; set; }
        public bool Keep { get; set; }
        public QualityModel Quality { get; set; }
        public List<CustomFormatResource> CustomFormats { get; set; }
        public int? CustomFormatScore { get; set; }
        public List<Language> Languages { get; set; }
        public string ReleaseGroup { get; set; }
        public MediaInfoResource MediaInfo { get; set; }
        public bool Missing { get; set; }
    }

    public class MovieOverviewResource
    {
        public int MovieId { get; set; }
        public string Title { get; set; }
        public int Year { get; set; }
        public List<MovieVersionResource> Versions { get; set; }
    }

    public class KeepResource
    {
        public bool? Keep { get; set; }

        /// <summary>The size of the file on the page. We do not turn Keep off for another file.</summary>
        public long? Size { get; set; }
    }

    public class CopyChangeResource
    {
        /// <summary>Null to use the picture size again.</summary>
        public int? CopyId { get; set; }
    }

    public static class MovieVersionResourceMapper
    {
        private const string MainPrefix = "main-";
        private const string ExtraPrefix = "extra-";

        public static MovieVersionResource ToResource(this MovieVersion version, Movie movie, ICustomFormatCalculationService formatCalculator, IDiskProvider diskProvider)
        {
            var movieFile = version.OfficialFile ?? MovieFileMapper.ToMovieFile(version.StoredFile, movie);
            var fileResource = movieFile.ToResource(movie, null, formatCalculator);

            return new MovieVersionResource
            {
                Id = GetId(version),
                MovieId = movie.Id,
                IsMain = version.IsMain,
                RelativePath = version.RelativePath,
                Path = fileResource.Path,
                Size = version.Size,
                DateAdded = fileResource.DateAdded,
                CopyId = version.CopyId,
                CopySetByUser = version.StoredFile?.CopyId != null,
                Keep = !version.IsReplaceable,
                Quality = fileResource.Quality,
                CustomFormats = fileResource.CustomFormats,
                CustomFormatScore = fileResource.CustomFormatScore,
                Languages = fileResource.Languages,
                ReleaseGroup = fileResource.ReleaseGroup,
                MediaInfo = fileResource.MediaInfo,
                Missing = !diskProvider.FileExists(fileResource.Path)
            };
        }

        public static string GetId(MovieVersion version)
        {
            return version.IsMain ? MainPrefix + version.OfficialFile.Id : ExtraPrefix + version.StoredFile.Id;
        }

        /// <summary>Split an id into the kind and the number, or return false when it is not valid.</summary>
        public static bool TryParseId(string id, out bool isMain, out int number)
        {
            isMain = id.StartsWith(MainPrefix, StringComparison.Ordinal);
            number = 0;

            return (isMain || id.StartsWith(ExtraPrefix, StringComparison.Ordinal)) &&
                   int.TryParse(id[(isMain ? MainPrefix : ExtraPrefix).Length..], out number);
        }
    }
}
