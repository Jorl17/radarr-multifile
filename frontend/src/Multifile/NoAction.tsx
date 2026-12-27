import React from 'react';
import styles from './NoAction.css';

/** An empty space as wide as an icon button, so that the other buttons in the
 * column line up. */
function NoAction() {
  return <span className={styles.noAction} />;
}

export default NoAction;
