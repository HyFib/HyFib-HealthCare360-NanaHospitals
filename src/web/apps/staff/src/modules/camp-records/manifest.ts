import { PeopleCommunityRegular } from '@fluentui/react-icons';
import type { ModuleManifest } from '@/lib/modules';
import { CAMP_RECORDS_PERMISSIONS as P } from './permissions';

const manifest: ModuleManifest = {
  id: 'camp-records',
  title: 'Camp records',
  section: 'patients',
  icon: PeopleCommunityRegular,
  order: 50,
  links: [
    {
      label: 'Record camp visitors',
      to: '/camp-records/enter',
      permission: P.enter,
      keywords: ['camp', 'people seen', 'camp patients', 'vitals', 'village camp', 'health camp', 'screening'],
    },
    {
      label: 'Find camp visitors',
      to: '/camp-records',
      permission: P.manage,
      keywords: ['camp', 'camp patients', 'trace', 'mobile number', 'aadhaar', 'village camp', 'health camp'],
    },
  ],
};

export default manifest;
