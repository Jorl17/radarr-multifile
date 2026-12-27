import React from 'react';
import Alert from 'Components/Alert';
import { kinds } from 'Helpers/Props';
import multifileText from 'Multifile/multifileText';
import { useVersions } from 'Multifile/useMultifile';
import MovieFileEditorTableContentConnector from './MovieFileEditorTableContentConnector';
import styles from './MovieFileEditorTable.css';

interface MovieFileEditorTableProps {
  movieId: number;
}

function MovieFileEditorTable(props: MovieFileEditorTableProps) {
  const { movieId } = props;
  const { data: versions, error } = useVersions(movieId);

  return (
    <div className={styles.container}>
      {error ? (
        <Alert kind={kinds.DANGER}>{multifileText('VersionsLoadError')}</Alert>
      ) : null}

      <MovieFileEditorTableContentConnector
        movieId={movieId}
        versions={versions}
      />
    </div>
  );
}

export default MovieFileEditorTable;
