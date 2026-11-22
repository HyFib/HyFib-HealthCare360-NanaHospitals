import { MessageBar, MessageBarBody, MessageBarTitle } from '@fluentui/react-components';
import type { OpenOrderLine } from './api';
import { formatNetCost } from './rateVariance';

/**
 * A receipt with no purchase order, when the vendor has orders open for the same items: it is not compared with them and
 * leaves them pending, so the store is told they exist (and the person who posts the receipt is shown them, in its approval).
 */
export function OpenOrdersNotice({ orders }: { orders: OpenOrderLine[] }) {
  if (orders.length === 0) {
    return null;
  }
  return (
    <MessageBar intent="warning" layout="multiline" style={{ marginTop: 12 }}>
      <MessageBarBody>
        <MessageBarTitle>This vendor has orders open for these items</MessageBarTitle>
        <ul style={{ margin: 0, paddingInlineStart: 20 }}>
          {orders.map((o) => (
            <li key={`${o.orderId}:${o.itemId}`}>
              {o.orderNumber}: {o.itemName} at {formatNetCost(o.netCost)} a unit
            </li>
          ))}
        </ul>
        A direct purchase is not compared with them and leaves them pending: choose the order above if this invoice is
        for one of them. The person who posts this receipt is shown them too.
      </MessageBarBody>
    </MessageBar>
  );
}
