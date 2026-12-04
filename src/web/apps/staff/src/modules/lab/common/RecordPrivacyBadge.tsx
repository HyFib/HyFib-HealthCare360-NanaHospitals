import { Badge, Tooltip } from '@fluentui/react-components';
import { LockClosedRegular } from '@fluentui/react-icons';
import type { RecordPrivacy } from './types';

/**
 * Marks a work-list row whose patient's chart the user may not open, as the ward screens mark it: "Restricted" for a
 * restricted (VIP) record, whose name the server sends as "Restricted patient", and "Confidential" for a record in a
 * sensitive category the user does not hold, whose free-text notes are left out. Nothing for any other row. The badge says
 * neither why nor which category, as the bed board does not.
 */
export function RecordPrivacyBadge({ isRestricted, isConfidential }: RecordPrivacy) {
  if (isRestricted) {
    return (
      <Tooltip
        content="Restricted record: the name and clinical details are hidden. Opening it asks for emergency access."
        relationship="description"
      >
        <Badge size="small" appearance="tint" color="subtle" icon={<LockClosedRegular />}>
          Restricted
        </Badge>
      </Tooltip>
    );
  }
  if (isConfidential) {
    return (
      <Tooltip
        content="Confidential record (a sensitive category you do not hold): free-text notes are left out of this list."
        relationship="description"
      >
        <Badge size="small" appearance="tint" color="subtle" icon={<LockClosedRegular />}>
          Confidential
        </Badge>
      </Tooltip>
    );
  }
  return null;
}
