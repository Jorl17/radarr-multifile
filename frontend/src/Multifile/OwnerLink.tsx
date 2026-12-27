import React from 'react';
import MovieTitleLink from 'Movie/MovieTitleLink';
import useMovie from 'Movie/useMovie';

interface OwnerLinkProps {
  movieId: number;
  title: string;
  year?: number;
}

function OwnerLink({ movieId, title, year }: OwnerLinkProps) {
  const movie = useMovie(movieId);

  if (!movie) {
    return <span>{title}</span>;
  }

  return (
    <MovieTitleLink titleSlug={movie.titleSlug} title={title} year={year} />
  );
}

export default OwnerLink;
