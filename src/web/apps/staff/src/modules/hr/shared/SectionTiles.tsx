import { Caption1, makeStyles, mergeClasses, Text, tokens } from '@fluentui/react-components';
import type { FluentIcon } from '@fluentui/react-icons';

export interface SectionTile<T extends string> {
  id: T;
  label: string;
  /** One short line under the label, as on the home screen's boxes. */
  description: string;
  icon: FluentIcon;
}

const useStyles = makeStyles({
  tiles: { display: 'grid', gap: '12px', gridTemplateColumns: 'repeat(auto-fill, minmax(200px, 1fr))' },
  tile: {
    display: 'flex',
    alignItems: 'flex-start',
    gap: '12px',
    padding: '14px 16px',
    textAlign: 'start',
    font: 'inherit',
    cursor: 'pointer',
    borderRadius: tokens.borderRadiusLarge,
    border: '1px solid transparent',
    backgroundColor: tokens.colorNeutralBackground1,
    boxShadow: tokens.shadow4,
    color: tokens.colorNeutralForeground1,
    transitionProperty: 'box-shadow, transform',
    transitionDuration: tokens.durationFaster,
    ':hover': { boxShadow: tokens.shadow8, transform: 'translateY(-1px)' },
    ':focus-visible': { outline: `2px solid ${tokens.colorStrokeFocus2}` },
  },
  selected: {
    border: `1px solid ${tokens.colorBrandStroke1}`,
    backgroundColor: tokens.colorBrandBackground2,
  },
  icon: { color: tokens.colorBrandForeground1, fontSize: '24px', display: 'flex', flexShrink: 0 },
  text: { display: 'flex', flexDirection: 'column', gap: '2px', minWidth: 0 },
  muted: { color: tokens.colorNeutralForeground3 },
});

/**
 * The parts of one record as boxes, laid out like the home screen's quick actions (Nana Hospitals asked for the
 * employee screen in boxes like the main menu, 18 December 2026). The open part is marked, and its content shows
 * below the boxes.
 */
export function SectionTiles<T extends string>({
  tiles,
  selected,
  onSelect,
  ariaLabel,
}: {
  tiles: SectionTile<T>[];
  selected: T;
  onSelect: (id: T) => void;
  ariaLabel: string;
}) {
  const styles = useStyles();
  return (
    <nav aria-label={ariaLabel} className={styles.tiles}>
      {tiles.map((tile) => {
        const Icon = tile.icon;
        const isSelected = tile.id === selected;
        return (
          <button
            key={tile.id}
            type="button"
            className={mergeClasses(styles.tile, isSelected && styles.selected)}
            aria-current={isSelected ? 'true' : undefined}
            onClick={() => onSelect(tile.id)}
          >
            <span className={styles.icon}>
              <Icon />
            </span>
            <span className={styles.text}>
              <Text weight="semibold">{tile.label}</Text>
              <Caption1 className={styles.muted}>{tile.description}</Caption1>
            </span>
          </button>
        );
      })}
    </nav>
  );
}
