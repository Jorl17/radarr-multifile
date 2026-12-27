import React from 'react';
import IconButton from 'Components/Link/IconButton';
import useModalOpenState from 'Helpers/Hooks/useModalOpenState';
import { icons } from 'Helpers/Props';
import multifileText from './multifileText';
import SetCopyModal from './SetCopyModal';
import Version from './Version';

interface EditCopyButtonProps {
  version: Version;
}

/** The edit button of an extra version. The copy is the only value that a
 * person can set for it. */
function EditCopyButton({ version }: EditCopyButtonProps) {
  const [isOpen, open, close] = useModalOpenState(false);
  const title = multifileText('SetCopy');

  return (
    <>
      <IconButton
        name={icons.EDIT}
        title={title}
        aria-label={title}
        onPress={open}
      />

      <SetCopyModal isOpen={isOpen} version={version} onModalClose={close} />
    </>
  );
}

export default EditCopyButton;
