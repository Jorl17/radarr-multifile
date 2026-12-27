import { sortBy } from 'lodash';
import React, { useCallback, useMemo, useState } from 'react';
import { Filter } from 'App/State/AppState';
import Alert from 'Components/Alert';
import LoadingIndicator from 'Components/Loading/LoadingIndicator';
import FilterMenu from 'Components/Menu/FilterMenu';
import PageContent from 'Components/Page/PageContent';
import PageContentBody from 'Components/Page/PageContentBody';
import PageToolbar from 'Components/Page/Toolbar/PageToolbar';
import PageToolbarSection from 'Components/Page/Toolbar/PageToolbarSection';
import TableRowCell from 'Components/Table/Cells/TableRowCell';
import Column from 'Components/Table/Column';
import Table from 'Components/Table/Table';
import TableBody from 'Components/Table/TableBody';
import TableRow from 'Components/Table/TableRow';
import { align, kinds } from 'Helpers/Props';
import MovieQuality from 'Movie/MovieQuality';
import formatBytes from 'Utilities/Number/formatBytes';
import translate from 'Utilities/String/translate';
import DeleteVersionButton from './DeleteVersionButton';
import EditCopyButton from './EditCopyButton';
import FileName from './FileName';
import multifileText from './multifileText';
import OwnerLink from './OwnerLink';
import { useVersionOverview } from './useMultifile';
import Version, { VersionOwner } from './Version';
import VersionCell from './VersionCell';
import { versionColumns } from './versionColumns';
import styles from './VersionsPage.css';

const columns: Column[] = [
  { name: 'title', label: () => translate('Movie'), isVisible: true },
  ...versionColumns,
  {
    name: 'resolution',
    label: () => multifileText('Resolution'),
    isVisible: true,
  },
  { name: 'quality', label: () => translate('Quality'), isVisible: true },
  { name: 'size', label: () => translate('Size'), isVisible: true },
  { name: 'name', label: () => translate('RelativePath'), isVisible: true },
  { name: 'actions', label: '', isVisible: true },
];

const filterLabels = {
  all: () => translate('All'),
  unknownCopy: () => multifileText('FilterUnknownCopy'),
  sameCopy: () => multifileText('FilterSameCopy'),
  replaceable: () => multifileText('FilterReplaceable'),
};

type FilterKey = keyof typeof filterLabels;

const predicates: Record<FilterKey, (versions: Version[]) => boolean> = {
  all: () => true,
  unknownCopy: (versions) => versions.some((v) => !v.copyId),
  sameCopy: (versions) =>
    new Set(versions.map((v) => v.copyId)).size < versions.length,
  replaceable: (versions) => versions.some((v) => !v.keep),
};

const filters: Filter[] = Object.entries(filterLabels).map(([key, label]) => ({
  key,
  label,
  filters: [],
}));

interface VersionRowProps {
  owner: VersionOwner;
  version: Version;
  isFirst: boolean;
}

function VersionRow({ owner, version, isFirst }: VersionRowProps) {
  const { movieId, title, year } = owner;
  const { quality, size, mediaInfo, relativePath } = version;

  return (
    <TableRow className={isFirst ? undefined : styles.continued}>
      <TableRowCell className={styles.title}>
        {isFirst ? (
          <OwnerLink movieId={movieId} title={title} year={year} />
        ) : null}
      </TableRowCell>

      {versionColumns.map(({ name }) => (
        <VersionCell key={name} name={name} version={version} />
      ))}

      <TableRowCell className={styles.resolution}>
        {mediaInfo?.resolution}
      </TableRowCell>

      <TableRowCell>
        <MovieQuality quality={quality} />
      </TableRowCell>

      <TableRowCell className={styles.size}>{formatBytes(size)}</TableRowCell>

      <TableRowCell className={styles.name}>
        <FileName name={relativePath} />
      </TableRowCell>

      <TableRowCell className={styles.actions}>
        <EditCopyButton version={version} />
        <DeleteVersionButton version={version} />
      </TableRowCell>
    </TableRow>
  );
}

/** Every movie with more than one file, to check how the files are sorted. */
function VersionsPage() {
  const { data, isLoading, error } = useVersionOverview();
  const [filterKey, setFilterKey] = useState<FilterKey>('all');

  const owners = useMemo(
    () =>
      sortBy(data, (owner) => owner.title.toLowerCase()).filter((owner) =>
        predicates[filterKey](owner.versions)
      ),
    [data, filterKey]
  );

  const handleFilterSelect = useCallback((key: string | number) => {
    setFilterKey(key as FilterKey);
  }, []);

  return (
    <PageContent title={multifileText('Versions')}>
      <PageToolbar>
        <PageToolbarSection alignContent={align.RIGHT}>
          <FilterMenu
            alignMenu={align.RIGHT}
            selectedFilterKey={filterKey}
            filters={filters}
            customFilters={[]}
            onFilterSelect={handleFilterSelect}
          />
        </PageToolbarSection>
      </PageToolbar>

      <PageContentBody>
        {isLoading ? <LoadingIndicator /> : null}

        {error ? (
          <Alert kind={kinds.DANGER}>
            {multifileText('VersionsLoadError')}
          </Alert>
        ) : null}

        {data && !owners.length ? (
          <Alert kind={kinds.INFO}>
            {multifileText(
              data.length ? 'VersionsFilterEmpty' : 'VersionsEmpty'
            )}
          </Alert>
        ) : null}

        {owners.length ? (
          <Table columns={columns}>
            <TableBody>
              {owners.flatMap((owner) =>
                owner.versions.map((version, index) => (
                  <VersionRow
                    key={version.id}
                    owner={owner}
                    version={version}
                    isFirst={index === 0}
                  />
                ))
              )}
            </TableBody>
          </Table>
        ) : null}
      </PageContentBody>
    </PageContent>
  );
}

export default VersionsPage;
