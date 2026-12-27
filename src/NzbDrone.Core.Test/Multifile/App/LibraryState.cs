using System.Collections.Generic;
using System.Linq;
using FluentAssertions;

namespace NzbDrone.Core.Test.Multifile
{
    public static partial class LibraryState
    {
        /// <summary>Check that the movie has one main file and is linked to it.</summary>
        private static void CheckMainFiles(MultifileTestApp app, Owner owner, List<OwnerVersion> versions, string because)
        {
            versions.Count(v => v.IsMain).Should().Be(versions.Any() ? 1 : 0, "a movie has one main file {0}", because);
            app.GetMovie(owner.Id).MovieFileId.Should().Be(versions.SingleOrDefault(v => v.IsMain)?.OfficialFile.Id ?? 0, "the movie is linked to its main file {0}", because);
        }
    }
}
