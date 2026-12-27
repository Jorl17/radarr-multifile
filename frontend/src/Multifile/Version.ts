import Language from 'Language/Language';
import { QualityModel } from 'Quality/Quality';
import CustomFormat from 'typings/CustomFormat';
import MediaInfo from 'typings/MediaInfo';

/** One file of a movie: the main file or an extra one. */
interface Version {
  id: string;
  movieId: number;
  isMain: boolean;
  relativePath: string;
  path: string;
  size: number;
  dateAdded: string;
  /** Missing when the copy is unknown. */
  copyId?: number | null;
  copySetByUser: boolean;
  keep: boolean;
  quality: QualityModel;
  customFormats: CustomFormat[];
  customFormatScore: number;
  languages: Language[];
  releaseGroup?: string;
  mediaInfo?: MediaInfo;
  missing: boolean;
}

export interface VersionOwner {
  movieId: number;
  title: string;
  year: number;
  versions: Version[];
}

export type ReleaseOutcome = 'replace' | 'add' | 'refuse';

/** What happens to the files of the movie when a person picks a release. */
export interface ReleaseResult {
  outcome: ReleaseOutcome;
  copyId?: number | null;
  replaces: string[];
  /** The reason of a refusal. The other outcomes have no message. */
  message?: string;
}

export default Version;
