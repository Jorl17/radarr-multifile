import { useMutation, useQuery } from '@tanstack/react-query';
import { sumBy } from 'lodash';
import { useMemo } from 'react';
import { CopiesSummary, getCopiesSummary } from './Copy';
import multifileRequest, {
  QUERY_KEY,
  queryClient,
  refreshMultifile,
} from './multifileRequest';
import Version, { VersionOwner } from './Version';

export interface MultifileStatus {
  firstScan: { running: boolean; done: number; total: number };
  recycleBinSet: boolean;
  blockedOwners: { movieId: number; title: string; reason: string }[];
  vanishedFiles: { movieId: number; title: string; relativePath: string }[];
  warnings: { id: number; movieId: number; title: string; message: string }[];
  version: string;
  modifiedBuild: string;
}

export interface RemovalConfig {
  removeDownloads: boolean;
  removeAfterDays: number;
  removeAtRatio: number | null;
}

export function useMultifileQuery<T>(path: string, staleTime = 0) {
  return useQuery(
    {
      queryKey: [QUERY_KEY, path],
      queryFn: () => multifileRequest<T>('GET', path),
      staleTime,
      retry: 1,
    },
    queryClient
  );
}

export function useVersions(movieId: number) {
  return useMultifileQuery<Version[]>(`/version?movieId=${movieId}`);
}

/** Every movie with more than one file. Each poster in the movie list uses
 * this, so we load it once and again only after a change. */
export function useVersionOverview() {
  return useMultifileQuery<VersionOwner[]>('/overview', Infinity);
}

function useOverviewVersions(movieId: number) {
  const { data } = useVersionOverview();

  return useMemo(
    () => data?.find((o) => o.movieId === movieId)?.versions ?? [],
    [data, movieId]
  );
}

export function useMovieCopies(movieId: number): CopiesSummary {
  const versions = useOverviewVersions(movieId);

  return useMemo(() => getCopiesSummary([versions]), [versions]);
}

function getTotalSize(versions: Version[], officialSize: number) {
  return versions.length
    ? sumBy(versions, (v) => (v.missing ? 0 : v.size))
    : officialSize;
}

/** The size of all files of a movie. The official size contains only the main
 * file, which is correct for a movie with one file. */
export function useTotalSize(movieId: number, officialSize: number) {
  return getTotalSize(useOverviewVersions(movieId), officialSize);
}

/** The sum of the sizes of all files of some movies. */
export function useLibrarySize(
  movies: { id: number; statistics?: { sizeOnDisk?: number } }[]
) {
  const { data } = useVersionOverview();

  return useMemo(() => {
    const versions = new Map(data?.map((o) => [o.movieId, o.versions]));

    return sumBy(movies, ({ id, statistics }) =>
      getTotalSize(versions.get(id) ?? [], statistics?.sizeOnDisk ?? 0)
    );
  }, [data, movies]);
}

export function useMultifileStatus() {
  return useMultifileQuery<MultifileStatus>('/status');
}

export function useRemovalConfig() {
  return useMultifileQuery<RemovalConfig>('/config');
}

/** A change on the server. Afterwards we load the shown data again. */
export function useMultifileChange<TVariables, TResult = unknown>(
  change: (variables: TVariables) => Promise<TResult>,
  {
    onSuccess,
    onError,
    isRefreshedOnError = true,
  }: {
    onSuccess?: (result: TResult) => void;
    onError?: (error: Error) => void;
    /** False when new data can remove the component that shows the error. */
    isRefreshedOnError?: boolean;
  } = {}
) {
  return useMutation(
    {
      mutationFn: change,
      onSuccess,
      onError,
      onSettled: (_result, error) => {
        if (error && !isRefreshedOnError) {
          return;
        }

        refreshMultifile();
        refreshMultifile.flush();
      },
    },
    queryClient
  );
}
