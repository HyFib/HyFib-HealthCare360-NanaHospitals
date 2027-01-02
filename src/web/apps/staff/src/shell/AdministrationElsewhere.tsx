import { Button, Caption1, makeStyles, tokens } from '@fluentui/react-components';
import { bridge } from '@hc360/core';
import { useNotify } from '@hc360/ui';
import { useEffect, useState } from 'react';

const useStyles = makeStyles({
  root: { padding: '4px 12px 8px' },
  note: { display: 'block', color: tokens.colorNeutralForeground3 },
  enrol: { marginTop: '8px' },
});

/**
 * Where administration went, for someone who holds it in a session that cannot use it (SRS SEC-08). In HC360 Desktop it
 * also offers to enrol this computer, which the first start lets people skip; a browser cannot be enrolled, so it only
 * says where to go.
 */
export function AdministrationElsewhere() {
  const styles = useStyles();
  const notify = useNotify();
  const [canEnrol, setCanEnrol] = useState(false);

  useEffect(() => {
    if (bridge.isDesktop) {
      void bridge.deviceInfo().then(
        (info) => setCanEnrol(info.canEnrol === true),
        () => setCanEnrol(false),
      );
    }
  }, []);

  const enrol = () => {
    bridge.enrolDevice().catch((error: unknown) => notify.error(error, 'Could not open the enrolment window'));
  };

  return (
    <div className={styles.root}>
      <Caption1 className={styles.note}>
        Users, roles, settings, devices, backups, integrations and the audit log open in HC360 Desktop on a computer IT
        has enrolled.
      </Caption1>
      {canEnrol && (
        <Button className={styles.enrol} size="small" onClick={enrol}>
          Enrol this computer
        </Button>
      )}
    </div>
  );
}
