import formatBytes from 'Utilities/Number/formatBytes';
import { useTotalSize } from './useMultifile';

interface TotalSizeProps {
  movieId: number;
  officialSize: number;
}

function TotalSize({ movieId, officialSize }: TotalSizeProps) {
  return formatBytes(useTotalSize(movieId, officialSize));
}

export default TotalSize;
