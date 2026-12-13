import { Caption1, Caption1Strong, makeStyles, Switch, Text, Title3, tokens } from '@fluentui/react-components';
import { Section } from '@hc360/ui';
import { blockedReason, featureNames, featureSections, stateLabel, type FeatureDto } from './api';

const useStyles = makeStyles({
  list: { display: 'flex', flexDirection: 'column', gap: '32px' },
  section: { display: 'flex', flexDirection: 'column', gap: '16px' },
  body: { display: 'flex', flexDirection: 'column', gap: '12px' },
  whenOff: {
    display: 'flex',
    flexDirection: 'column',
    gap: '2px',
    paddingLeft: '12px',
    borderLeft: `3px solid ${tokens.colorNeutralStroke2}`,
  },
  notes: { display: 'flex', flexDirection: 'column', gap: '2px' },
  muted: { color: tokens.colorNeutralForeground3 },
});

/**
 * The feature switches in the sections the server gives, one card per switch: what the feature does, what stops while it
 * is off, what it needs and what needs it, and its switch (On or Off beside it, as in Windows settings). A switch that
 * cannot change as the others stand says what to change first, and waits. Turning a switch calls `onChange`; the screen
 * asks before anything is turned off.
 */
export function FeatureList({
  features,
  saving,
  onChange,
}: {
  features: FeatureDto[];
  /** A change is being saved: the switches wait for it. */
  saving: boolean;
  onChange: (feature: FeatureDto, enabled: boolean) => void;
}) {
  const styles = useStyles();
  return (
    <div className={styles.list}>
      {featureSections(features).map((section) => (
        <div key={section.code} role="group" aria-labelledby={`features-${section.code}`} className={styles.section}>
          <Title3 as="h2" id={`features-${section.code}`}>
            {section.name}
          </Title3>
          {section.features.map((feature) => {
            const blocked = blockedReason(feature, features);
            const blockedId = `feature-blocked-${feature.code}`;
            return (
              <Section
                key={feature.key}
                title={feature.name}
                actions={
                  <Switch
                    checked={feature.enabled}
                    disabled={saving || blocked !== null}
                    label={stateLabel(feature.enabled)}
                    labelPosition="before"
                    aria-label={feature.name}
                    aria-describedby={blocked ? blockedId : undefined}
                    onChange={(_, data) => onChange(feature, data.checked)}
                  />
                }
              >
                <div className={styles.body}>
                  <Text block>{feature.description}</Text>
                  <div className={styles.whenOff}>
                    <Caption1Strong>When it is off</Caption1Strong>
                    <Caption1 className={styles.muted}>{feature.whenOff}</Caption1>
                  </div>
                  <div className={styles.notes}>
                    {feature.needs.length > 0 && (
                      <Caption1 className={styles.muted}>Needs {featureNames(feature.needs, features)}.</Caption1>
                    )}
                    {feature.neededBy.length > 0 && (
                      <Caption1 className={styles.muted}>
                        Needed by {featureNames(feature.neededBy, features)}.
                      </Caption1>
                    )}
                    {feature.endpoints === 0 && (
                      <Caption1 className={styles.muted}>
                        Not enforced yet: its screens and API keep working while it is off. The change is recorded all
                        the same.
                      </Caption1>
                    )}
                    {blocked && <Caption1Strong id={blockedId}>{blocked}</Caption1Strong>}
                  </div>
                </div>
              </Section>
            );
          })}
        </div>
      ))}
    </div>
  );
}
