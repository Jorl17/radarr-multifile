using System;
using System.Linq;
using NzbDrone.Common.Extensions;
using NzbDrone.Core.MediaFiles.Events;
using NzbDrone.Core.Messaging.Events;
using NzbDrone.Core.Multifile.Files;
using NzbDrone.Core.Multifile.Storage;

namespace NzbDrone.Core.Multifile.Movies
{
    public interface IMovieRenames
    {
        /// <summary>
        /// Lock the movie for a rename, and link only the extra files that belong to
        /// the main file, so only those are renamed with it.
        /// </summary>
        IDisposable Start(int movieId);
    }

    public class MovieRenames : IMovieRenames, IHandle<MovieFileRenamedEvent>
    {
        private readonly IMultifileFileRepository _multifileFileRepository;
        private readonly IMovieReconciler _reconciler;
        private readonly IMovieExtraFiles _extraFiles;
        private readonly IOwnerLocks _ownerLocks;

        public MovieRenames(IMultifileFileRepository multifileFileRepository,
                            IMovieReconciler reconciler,
                            IMovieExtraFiles extraFiles,
                            IOwnerLocks ownerLocks)
        {
            _multifileFileRepository = multifileFileRepository;
            _reconciler = reconciler;
            _extraFiles = extraFiles;
            _ownerLocks = ownerLocks;
        }

        public IDisposable Start(int movieId)
        {
            var ownerLock = _ownerLocks.Enter(movieId);

            try
            {
                _reconciler.Reconcile(movieId);
                _extraFiles.CorrectLinks(movieId);

                return ownerLock;
            }
            catch
            {
                ownerLock.Dispose();
                throw;
            }
        }

        public void Handle(MovieFileRenamedEvent message)
        {
            var movie = message.Movie;
            var previousPath = movie.Path.GetRelativePath(message.OriginalPath);

            var storedFile = _multifileFileRepository.GetByOwner(movie.Id)
                .FirstOrDefault(f => RelativePaths.AreSame(f.RelativePath, previousPath));

            if (storedFile == null)
            {
                return;
            }

            storedFile.RelativePath = message.MovieFile.RelativePath;
            _multifileFileRepository.Update(storedFile);
        }
    }
}
