import React from 'react';
import useLanguageName from 'Language/useLanguageName';
import MediaInfoModel from 'typings/MediaInfo';
import translate from 'Utilities/String/translate';
import useMovieFile from './useMovieFile';

function formatLanguages(
  languages: string[] | undefined,
  getLanguageName: (code: string) => string
) {
  if (!languages) {
    return null;
  }

  const splitLanguages = [...new Set(languages)].map((l) => {
    const simpleLanguage = l.split('_')[0];

    if (simpleLanguage === 'und') {
      return translate('Unknown');
    }

    return getLanguageName(simpleLanguage);
  });

  if (splitLanguages.length > 3) {
    return (
      <span title={splitLanguages.join(', ')}>
        {splitLanguages.slice(0, 2).join(', ')}, {splitLanguages.length - 2}{' '}
        more
      </span>
    );
  }

  return <span>{splitLanguages.join(', ')}</span>;
}

export type MediaInfoType =
  | 'audio'
  | 'audioLanguages'
  | 'subtitles'
  | 'video'
  | 'videoDynamicRangeType';

interface MediaInfoProps {
  movieFileId?: number;
  mediaInfo?: MediaInfoModel;
  type: MediaInfoType;
}

function MediaInfo({ movieFileId, mediaInfo, type }: MediaInfoProps) {
  const getLanguageName = useLanguageName();
  const movieFile = useMovieFile(movieFileId);
  const fileMediaInfo = movieFile?.mediaInfo ?? mediaInfo;

  if (!fileMediaInfo) {
    return null;
  }

  const {
    audioStreams = [],
    subtitleStreams = [],
    videoCodec,
    videoDynamicRangeType,
  } = fileMediaInfo;

  if (type === 'audio') {
    const [
      { channels: audioChannels, codec: audioCodec } = {
        channels: null,
        codec: null,
      },
    ] = audioStreams;

    return (
      <span>
        {audioCodec ? audioCodec : ''}

        {audioCodec && audioChannels ? ' - ' : ''}

        {audioChannels ? audioChannels.toFixed(1) : ''}
      </span>
    );
  }

  if (type === 'audioLanguages') {
    return formatLanguages(
      audioStreams.map(({ language }) => language),
      getLanguageName
    );
  }

  if (type === 'subtitles') {
    return formatLanguages(
      subtitleStreams.map(({ language }) => language),
      getLanguageName
    );
  }

  if (type === 'video') {
    return <span>{videoCodec}</span>;
  }

  if (type === 'videoDynamicRangeType') {
    return <span>{videoDynamicRangeType}</span>;
  }

  return null;
}

export default MediaInfo;
