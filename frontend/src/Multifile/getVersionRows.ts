import { orderBy } from 'lodash';
import { MovieFile } from 'MovieFile/MovieFile';
import Version from './Version';

type VersionRow = Partial<MovieFile> & { id: number; version?: Version };

/** The rows of the official file table: the main file with its official data,
 * then the other versions. Those have the id 0, because they have no row in
 * the official table. Without versions we return only the official files. */
export default function getVersionRows(
  officialFiles: MovieFile[],
  versions: Version[] | undefined,
  sortKey: string,
  sortDirection: string
): VersionRow[] {
  if (!versions) {
    return officialFiles;
  }

  const rows = versions.map((version): VersionRow => {
    const { id, ...file } = version;

    if (version.isMain) {
      const official = officialFiles.find((f) => id === `main-${f.id}`);

      return { ...file, id: 0, ...official, version };
    }

    return { ...file, id: 0, version };
  });

  return orderBy(
    rows,
    [(row) => row.version?.isMain, sortKey],
    ['desc', sortDirection === 'descending' ? 'desc' : 'asc']
  );
}
