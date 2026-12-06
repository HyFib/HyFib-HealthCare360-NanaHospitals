import type { Language } from '@/i18n';
import { api } from './api';
import type { PaymentCheckout, PortalStartedPayment } from './types';

/**
 * Opens the payment gateway's checkout for an order the server created, and reports how it ended. The portal never
 * handles card numbers or UPI PINs: the gateway's own page does, and the server verifies every payment (signature
 * or server-to-server status) before anything is recorded.
 *
 * Providers (Integrations/Payments): "razorpay" → Razorpay Standard Checkout (script loaded only when the patient taps
 * Pay); "simulator" → training gateway whose orders are captured at once on the server; any provider that returns
 * a hosted payment link ("cashfree" always does: no Cashfree script runs in the portal) → the page is opened in this
 * tab. Nothing about the payment is kept in the browser: the server remembers which payment was started last, and the
 * page the gateway sends the patient back to (/payment-return) asks it (`latestPayment`), then opens that bill or
 * appointment, whose page confirms the payment with the gateway, server to server. That works in a new tab too, as when
 * the phone closed the browser while the patient was in a UPI app.
 */

export type CheckoutOutcome =
  /** The gateway returned proof of payment (Razorpay: order id, payment id, signature) for the server to verify. */
  | { kind: 'completed'; orderId: string; paymentId: string; signature: string }
  /** Training gateway: the order is already captured; ask the server to confirm it. */
  | { kind: 'captured' }
  /** The patient was sent to the gateway's hosted page (this page is being left). */
  | { kind: 'redirected' }
  | { kind: 'dismissed' }
  | { kind: 'failed' }
  | { kind: 'unavailable' };

export interface CheckoutContext {
  hospital: string;
  description: string;
  language: Language;
  /**
   * Asks the server for a hosted payment page when the gateway's checkout cannot open here (its script is blocked by the
   * network or the browser) and the order came without one. Null when none could be made.
   */
  hostedLink?: () => Promise<string | null>;
}

const RAZORPAY_SRC = 'https://checkout.razorpay.com/v1/checkout.js';
const SCRIPT_TIMEOUT_MS = 15_000;

/** Razorpay Checkout's own codes for the portal's languages; English is its default. */
const CHECKOUT_LANGUAGES: Partial<Record<Language, string>> = { hi: 'hi', ta: 'tam' };

interface RazorpayResponse {
  razorpay_payment_id: string;
  razorpay_order_id: string;
  razorpay_signature: string;
}

interface RazorpayInstance {
  open(): void;
  on(event: 'payment.failed', handler: () => void): void;
}

type RazorpayConstructor = new (options: Record<string, unknown>) => RazorpayInstance;

declare global {
  interface Window {
    Razorpay?: RazorpayConstructor;
  }
}

let loading: Promise<RazorpayConstructor> | null = null;

function loadRazorpay(): Promise<RazorpayConstructor> {
  if (window.Razorpay) {
    return Promise.resolve(window.Razorpay);
  }
  loading ??= new Promise<RazorpayConstructor>((resolve, reject) => {
    const script = document.createElement('script');
    const fail = () => {
      clearTimeout(timer);
      script.remove();
      loading = null;
      reject(new Error('The payment page could not be loaded.'));
    };
    const timer = setTimeout(fail, SCRIPT_TIMEOUT_MS);
    script.src = RAZORPAY_SRC;
    script.async = true;
    script.referrerPolicy = 'no-referrer';
    script.onload = () => {
      clearTimeout(timer);
      if (window.Razorpay) {
        resolve(window.Razorpay);
      } else {
        fail();
      }
    };
    // Also fires when the hospital server's Content-Security-Policy does not allow the gateway's script.
    script.onerror = fail;
    document.head.appendChild(script);
  });
  return loading;
}

/** Only real https pages are opened (the training gateway's links point at a reserved ".invalid" host). */
export function isUsablePaymentLink(url: string | null | undefined): url is string {
  if (!url) {
    return false;
  }
  try {
    const parsed = new URL(url);
    return parsed.protocol === 'https:' && !parsed.hostname.endsWith('.invalid');
  } catch {
    return false;
  }
}

export function isTrainingGateway(checkout: Pick<PaymentCheckout, 'provider'>): boolean {
  return checkout.provider.toLowerCase() === 'simulator';
}

export async function runCheckout(checkout: PaymentCheckout, context: CheckoutContext): Promise<CheckoutOutcome> {
  const provider = checkout.provider.toLowerCase();

  if (provider === 'simulator') {
    return { kind: 'captured' };
  }

  if (provider === 'razorpay' && checkout.checkoutKey) {
    let Razorpay: RazorpayConstructor;
    try {
      Razorpay = await loadRazorpay();
    } catch {
      if (isUsablePaymentLink(checkout.paymentLinkUrl)) {
        return openHostedPage(checkout.paymentLinkUrl);
      }
      const link = context.hostedLink ? await context.hostedLink() : null;
      return isUsablePaymentLink(link) ? openHostedPage(link) : { kind: 'unavailable' };
    }
    return new Promise<CheckoutOutcome>((resolve) => {
      let failedOnce = false;
      const instance = new Razorpay({
        key: checkout.checkoutKey,
        order_id: checkout.orderId,
        amount: Math.round(checkout.amount * 100),
        currency: checkout.currency || 'INR',
        name: context.hospital,
        description: context.description,
        theme: { color: '#0A7CA7' },
        config: CHECKOUT_LANGUAGES[context.language]
          ? { display: { language: CHECKOUT_LANGUAGES[context.language] } }
          : undefined,
        modal: {
          escape: true,
          confirm_close: true,
          ondismiss: () => resolve({ kind: failedOnce ? 'failed' : 'dismissed' }),
        },
        handler: (response: RazorpayResponse) =>
          resolve({
            kind: 'completed',
            orderId: response.razorpay_order_id,
            paymentId: response.razorpay_payment_id,
            signature: response.razorpay_signature,
          }),
      });
      // Razorpay keeps its window open after a failed attempt so the patient can retry with another method.
      instance.on('payment.failed', () => {
        failedOnce = true;
      });
      instance.open();
    });
  }

  if (isUsablePaymentLink(checkout.paymentLinkUrl)) {
    return openHostedPage(checkout.paymentLinkUrl);
  }
  return { kind: 'unavailable' };
}

function openHostedPage(url: string): CheckoutOutcome {
  window.location.assign(url);
  return { kind: 'redirected' };
}

/**
 * The online payment started last in the portal, within the hour, for someone on the signed-in number: the bill (with
 * the gateway order to confirm) or the appointment the patient left this page to pay on the gateway's own page.
 * Undefined when there is none, for example for a patient who paid a link the hospital sent by SMS.
 */
export function latestPayment(signal?: AbortSignal): Promise<PortalStartedPayment | undefined> {
  return api.get<PortalStartedPayment | undefined>('/api/v1/portal/payments/latest', { signal });
}
