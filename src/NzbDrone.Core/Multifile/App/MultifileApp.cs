using NzbDrone.Core.Profiles.Qualities;

namespace NzbDrone.Core.Multifile.Storage
{
    /// <summary>What is different in this app for the shared code.</summary>
    public static class MultifileApp
    {
        /// <summary>The official table that the owner ids belong to.</summary>
        public const string OwnerTable = "Movies";

        /// <summary>The columns of MultifileFiles that only this app has.</summary>
        public const string FileColumns = @"""Edition"" TEXT";

        /// <summary>Register the converters for the types in these columns.</summary>
        public static void MapTypes()
        {
        }

        public static QualityProfile CloneProfile(QualityProfile profile)
        {
            return new QualityProfile
            {
                Id = profile.Id,
                Name = profile.Name,
                Cutoff = profile.Cutoff,
                Items = profile.Items,
                MinFormatScore = profile.MinFormatScore,
                CutoffFormatScore = profile.CutoffFormatScore,
                MinUpgradeFormatScore = profile.MinUpgradeFormatScore,
                FormatItems = profile.FormatItems,
                Language = profile.Language,
                UpgradeAllowed = profile.UpgradeAllowed
            };
        }
    }
}
