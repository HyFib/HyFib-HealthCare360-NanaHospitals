import { ArrowSwapRegular, BoxMultipleRegular, BoxRegular } from '@fluentui/react-icons';
import type { ModuleManifest, NavAudience } from '@/lib/modules';
import { PHARMACY_PERMISSIONS } from '@/modules/pharmacy/permissions';
import {
  ADJUSTMENT_READERS,
  CATALOG_READERS,
  COLD_CHAIN_READERS,
  INDENT_READERS,
  REPORT_READERS,
  STORE_READERS,
  SUPPLY_PERMISSIONS as S,
  TRANSFER_READERS,
} from './permissions';
import { NearExpiryStockWidget } from './widgets';

// At the hospital's pharmacy the stores are its masters' to look after (asked for on 30 Dec 2026). The counter asks for and
// sends stock from its home instead.
const STORES: NavAudience = 'not-counter';

const manifest: ModuleManifest = {
  id: 'inventory',
  title: 'Stores and inventory',
  section: 'pharmacy',
  icon: BoxMultipleRegular,
  order: 20,
  links: [
    {
      label: 'Store overview',
      to: '/inventory',
      permission: S.stockRead,
      audience: STORES,
      keywords: ['inventory', 'stock value', 'dashboard'],
    },
    {
      label: 'Stock and batches',
      to: '/inventory/stock',
      permission: S.stockRead,
      audience: STORES,
      keywords: ['on hand', 'batch', 'expiry', 'fefo', 'block'],
    },
    {
      label: 'Cold chain',
      to: '/inventory/cold-chain',
      permission: COLD_CHAIN_READERS,
      audience: STORES,
      keywords: ['temperature', 'refrigerator', 'fridge', 'freezer', 'vaccine', 'insulin', 'excursion', 'logger'],
    },
    {
      label: 'Stock ledger',
      to: '/inventory/ledger',
      permission: S.stockRead,
      audience: STORES,
      keywords: ['stock card', 'movement', 'running balance'],
    },
    {
      label: 'Indents',
      to: '/inventory/indents',
      permission: INDENT_READERS,
      audience: STORES,
      keywords: ['requisition', 'issue', 'sub-store', 'department'],
    },
    {
      label: 'Transfers',
      to: '/inventory/transfers',
      permission: TRANSFER_READERS,
      audience: STORES,
      keywords: ['stock transfer', 'send', 'receive', 'in transit'],
    },
    {
      label: 'Stock counts',
      to: '/inventory/counts',
      permission: [S.counts, S.adjustmentsApprove, S.stockRead],
      audience: STORES,
      keywords: ['physical count', 'audit', 'count sheet'],
    },
    {
      label: 'Adjustments',
      to: '/inventory/adjustments',
      permission: ADJUSTMENT_READERS,
      audience: STORES,
      keywords: ['write-off', 'damage', 'breakage', 'variance'],
    },
    {
      label: 'Inventory reports',
      to: '/inventory/reports',
      permission: REPORT_READERS,
      audience: STORES,
      keywords: ['near expiry', 'valuation', 'reorder', 'abc', 'ved', 'fsn'],
    },
    {
      label: 'Item master',
      to: '/inventory/items',
      permission: CATALOG_READERS,
      audience: STORES,
      keywords: ['drug master', 'hsn', 'gst', 'schedule'],
    },
    {
      label: 'Item categories',
      to: '/inventory/categories',
      permission: CATALOG_READERS,
      audience: STORES,
      keywords: ['groups'],
    },
    {
      label: 'Stores',
      to: '/inventory/stores',
      permission: STORE_READERS,
      audience: STORES,
      keywords: ['central store', 'sub-store', 'location'],
    },
  ],
  quickActions: [
    {
      label: 'Raise store indent',
      to: '/inventory/indents',
      permission: S.indentsRaise,
      icon: BoxRegular,
      description: 'Request items from the central store',
    },
    {
      label: 'Stock transfers',
      to: '/inventory/transfers',
      permission: S.transfers,
      audience: 'pharmacy',
      icon: ArrowSwapRegular,
      description: 'Send stock to another store, or receive it',
    },
  ],
  widgets: [
    {
      id: 'inventory-near-expiry',
      permission: [
        S.stockRead,
        PHARMACY_PERMISSIONS.queueRead,
        PHARMACY_PERMISSIONS.sales,
        PHARMACY_PERMISSIONS.ipIssue,
      ],
      span: 2,
      order: 45,
      component: NearExpiryStockWidget,
    },
  ],
};

export default manifest;
