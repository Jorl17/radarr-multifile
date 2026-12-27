import React from 'react';
import CopiesSign from './CopiesSign';
import { useMovieCopies } from './useMultifile';
import styles from './MovieCopiesSign.css';

interface MovieCopiesSignProps {
  movieId: number;
  isOnPoster?: boolean;
}

function MovieCopiesSign({
  movieId,
  isOnPoster = false,
}: MovieCopiesSignProps) {
  return (
    <CopiesSign
      {...useMovieCopies(movieId)}
      className={isOnPoster ? styles.poster : styles.sign}
    />
  );
}

export default MovieCopiesSign;
