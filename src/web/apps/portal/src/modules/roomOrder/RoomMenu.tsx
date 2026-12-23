import {
  Badge,
  Button,
  Field,
  makeStyles,
  Radio,
  RadioGroup,
  Spinner,
  Textarea,
  tokens,
} from '@fluentui/react-components';
import { AddRegular, SubtractRegular } from '@fluentui/react-icons';
import { isApiError } from '@hc360/core';
import { useLeaveGuard } from '@hc360/ui';
import { useRef, useState, type ReactNode } from 'react';
import { Notice } from '@/components/States';
import { useFormat } from '@/i18n/useFormat';
import { useT } from '@/i18n';
import { describeError } from '@/lib/errors';
import type { PlaceRoomOrderRequest, PublicMenuItem, PublicRoomMenu, PublicRoomOrder, RoomOrderFor } from './api';
import {
  CATEGORY_KEY,
  cartLines,
  cartTotal,
  changeQuantity,
  lineAmount,
  menuSections,
  NOTES_MAX,
  type Cart,
} from './model';

const useStyles = makeStyles({
  form: { display: 'flex', flexDirection: 'column', gap: '24px' },
  section: { border: 'none', margin: 0, padding: 0, minWidth: 0, display: 'flex', flexDirection: 'column' },
  heading: { margin: '0 0 4px', fontSize: tokens.fontSizeBase500, fontWeight: tokens.fontWeightSemibold },
  item: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: '8px 12px',
    padding: '12px 0',
    borderBottom: `1px solid ${tokens.colorNeutralStroke3}`,
  },
  itemText: { display: 'flex', flexDirection: 'column', gap: '2px', minWidth: '160px', flex: '1 1 180px' },
  itemName: { fontSize: tokens.fontSizeBase400, fontWeight: tokens.fontWeightSemibold },
  muted: { color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase200 },
  price: { fontSize: tokens.fontSizeBase300 },
  stepper: { display: 'flex', alignItems: 'center', gap: '4px' },
  count: {
    minWidth: '28px',
    textAlign: 'center',
    fontWeight: tokens.fontWeightSemibold,
    fontSize: tokens.fontSizeBase400,
  },
  marker: {
    display: 'inline-flex',
    alignItems: 'center',
    justifyContent: 'center',
    width: '14px',
    height: '14px',
    border: '1.5px solid',
    borderRadius: '2px',
    marginRight: '6px',
    verticalAlign: 'middle',
    flexShrink: 0,
  },
  dot: { width: '7px', height: '7px', borderRadius: '50%', backgroundColor: 'currentColor' },
  veg: { color: tokens.colorPaletteGreenForeground1 },
  nonVeg: { color: tokens.colorPaletteRedForeground1 },
  summary: {
    display: 'flex',
    flexDirection: 'column',
    gap: '8px',
    padding: '16px',
    border: `1px solid ${tokens.colorNeutralStroke2}`,
    borderRadius: tokens.borderRadiusXLarge,
    backgroundColor: tokens.colorNeutralBackground1,
  },
  summaryLine: { display: 'flex', justifyContent: 'space-between', gap: '12px' },
  total: { fontWeight: tokens.fontWeightSemibold, fontSize: tokens.fontSizeBase500 },
  note: { margin: 0, color: tokens.colorNeutralForeground2 },
  submit: { alignSelf: 'stretch', '@media (min-width: 640px)': { alignSelf: 'flex-start', minWidth: '240px' } },
});

/**
 * The bed's menu as an order to put together (CAN-05): how many of each item, who the food is for (the ward checks food
 * for the patient against their diet), a note for the kitchen, and the total, which is charged to the patient's bill
 * only once the canteen hands the food over at the bed.
 */
export function RoomMenu({
  menu,
  status,
  onPlace,
  onError,
}: {
  menu: PublicRoomMenu;
  /** "Checking your browser…" while the anti-automation check runs (lib/proofOfWork). */
  status?: ReactNode;
  onPlace: (request: PlaceRoomOrderRequest) => Promise<PublicRoomOrder>;
  /** Handles an error the page shows itself (a code no longer in use); true when it did. */
  onError?: (error: unknown) => boolean;
}) {
  const styles = useStyles();
  const t = useT();
  const format = useFormat();
  const [cart, setCart] = useState<Cart>({});
  const [orderFor, setOrderFor] = useState<RoomOrderFor | null>(null);
  const [notes, setNotes] = useState('');
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<{ field: 'items' | 'for' | 'notes' | 'form'; message: string } | null>(null);

  const lines = cartLines(menu, cart);
  const total = cartTotal(menu, cart);
  const dirty = lines.length > 0 || notes.trim() !== '';
  // Leaving the page with an order put together asks first (SRS UX-08).
  useLeaveGuard({ dirty, busy });

  const change = (item: PublicMenuItem, by: 1 | -1) => {
    if (by === 1 && !cart[item.id] && lines.length >= menu.maxLines) {
      setProblem({ field: 'items', message: t('roomOrder.tooManyLines', { count: menu.maxLines }) });
      return;
    }
    setProblem(null);
    setCart((current) => changeQuantity(current, item.id, by, menu.maxQuantity));
  };

  const submit = async () => {
    if (busy) {
      return;
    }
    if (lines.length === 0) {
      setProblem({ field: 'items', message: t('roomOrder.empty') });
      return;
    }
    if (!orderFor) {
      setProblem({ field: 'for', message: t('roomOrder.for.required') });
      return;
    }
    if (notes.trim().length > NOTES_MAX) {
      setProblem({ field: 'notes', message: t('roomOrder.notes.tooLong') });
      return;
    }
    setProblem(null);
    setBusy(true);
    try {
      await onPlace({
        for: orderFor,
        lines: lines.map((line) => ({ menuItemId: line.item.id, quantity: line.quantity })),
        notes: notes.trim() || null,
      });
      setCart({});
      setNotes('');
      setOrderFor(null);
    } catch (error) {
      if (!onError?.(error)) {
        const message =
          isApiError(error) && error.isValidation
            ? Object.values(error.fieldErrors).flat().join(' ') || describeError(error, t, 'errors.saveTitle').message
            : describeError(error, t, 'errors.saveTitle').message;
        setProblem({ field: 'form', message });
      }
    } finally {
      setBusy(false);
    }
  };

  const sections = menuSections(menu.items);
  if (sections.length === 0) {
    return <Notice intent="info">{t('roomOrder.menu.empty')}</Notice>;
  }

  return (
    <form
      className={styles.form}
      noValidate
      onSubmit={(event) => {
        event.preventDefault();
        void submit();
      }}
    >
      {sections.map((section) => (
        <section key={section.category} className={styles.section} aria-labelledby={`menu-${section.category}`}>
          <h2 id={`menu-${section.category}`} className={styles.heading}>
            {t(CATEGORY_KEY[section.category])}
          </h2>
          {section.items.map((item) => (
            <MenuRow
              key={item.id}
              item={item}
              quantity={cart[item.id] ?? 0}
              maxQuantity={menu.maxQuantity}
              disabled={busy}
              onChange={(by) => change(item, by)}
            />
          ))}
        </section>
      ))}
      {problem?.field === 'items' && <Notice intent="warning">{problem.message}</Notice>}

      <Field
        label={t('roomOrder.for')}
        required
        hint={orderFor === 'Patient' ? t('roomOrder.for.patientHint') : undefined}
        validationMessage={problem?.field === 'for' ? problem.message : undefined}
      >
        <RadioGroup
          value={orderFor ?? ''}
          onChange={(_, data) => {
            setOrderFor(data.value as RoomOrderFor);
            setProblem(null);
          }}
        >
          <Radio value="Patient" label={t('roomOrder.for.Patient')} />
          <Radio value="Attendant" label={t('roomOrder.for.Attendant')} />
        </RadioGroup>
      </Field>

      <Field
        label={t('roomOrder.notes')}
        hint={t('roomOrder.notes.hint')}
        validationMessage={problem?.field === 'notes' ? problem.message : undefined}
      >
        <Textarea value={notes} maxLength={NOTES_MAX} resize="vertical" onChange={(_, data) => setNotes(data.value)} />
      </Field>

      <div className={styles.summary} aria-live="polite">
        <strong>{t('roomOrder.yourOrder')}</strong>
        {lines.map((line) => (
          <span key={line.item.id} className={styles.summaryLine}>
            <span>
              {line.quantity} × {line.item.name}
            </span>
            <span>{format.inr(lineAmount(line.item, line.quantity))}</span>
          </span>
        ))}
        <span className={`${styles.summaryLine} ${styles.total}`}>
          <span>{t('roomOrder.total')}</span>
          <span>{format.inr(total)}</span>
        </span>
        <p className={styles.note}>{t('roomOrder.billNote')}</p>
        {menu.dailyLimit !== null && (
          <p className={styles.note}>
            {t('roomOrder.dailyLimit', { amount: format.inr(menu.dailyLimit, { whole: true }) })}
          </p>
        )}
      </div>

      {problem?.field === 'form' && <Notice intent="error">{problem.message}</Notice>}
      <Button
        type="submit"
        appearance="primary"
        size="large"
        className={styles.submit}
        disabledFocusable={busy}
        icon={busy ? <Spinner size="tiny" aria-hidden /> : undefined}
      >
        {busy ? t('common.sending') : t('roomOrder.submit')}
      </Button>
      {status}
    </form>
  );
}

function MenuRow({
  item,
  quantity,
  maxQuantity,
  disabled,
  onChange,
}: {
  item: PublicMenuItem;
  quantity: number;
  maxQuantity: number;
  disabled: boolean;
  onChange: (by: 1 | -1) => void;
}) {
  const styles = useStyles();
  const t = useT();
  const format = useFormat();
  const more = useRef<HTMLButtonElement>(null);
  return (
    <div className={styles.item}>
      <span className={styles.itemText}>
        <span className={styles.itemName}>
          <span
            className={`${styles.marker} ${item.isVeg ? styles.veg : styles.nonVeg}`}
            role="img"
            aria-label={t(item.isVeg ? 'roomOrder.veg' : 'roomOrder.nonVeg')}
          >
            <span className={styles.dot} />
          </span>
          {item.name}
        </span>
        {item.description && <span className={styles.muted}>{item.description}</span>}
        <span className={styles.price}>
          {format.inr(item.price)}
          {!item.priceIncludesGst && item.gstRate > 0 && (
            <span className={styles.muted}> {t('roomOrder.plusGst', { rate: item.gstRate })}</span>
          )}
        </span>
      </span>
      {item.soldOut ? (
        <Badge appearance="tint" color="informative" size="large">
          {t('roomOrder.soldOut')}
        </Badge>
      ) : (
        // The + button stays the same element from "Add" to "One more", so focus stays on it; taking the last one off
        // moves focus to it before the − button goes.
        <span className={styles.stepper}>
          {quantity > 0 && (
            <>
              <Button
                icon={<SubtractRegular />}
                onClick={() => {
                  if (quantity === 1) {
                    more.current?.focus();
                  }
                  onChange(-1);
                }}
                disabledFocusable={disabled}
                aria-label={t('roomOrder.oneLess', { item: item.name })}
              />
              <span className={styles.count}>{quantity}</span>
            </>
          )}
          <Button
            ref={more}
            icon={<AddRegular />}
            onClick={() => onChange(1)}
            disabledFocusable={disabled || quantity >= maxQuantity}
            aria-label={t(quantity === 0 ? 'roomOrder.addItem' : 'roomOrder.oneMore', { item: item.name })}
          >
            {quantity === 0 ? t('roomOrder.add') : undefined}
          </Button>
        </span>
      )}
    </div>
  );
}
