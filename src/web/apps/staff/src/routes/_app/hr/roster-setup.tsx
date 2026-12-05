import {
  Button,
  Dialog,
  DialogActions,
  DialogBody,
  DialogContent,
  DialogSurface,
  DialogTitle,
  Field,
  Input,
  Select,
  Spinner,
  Switch,
  Text,
} from '@fluentui/react-components';
import { AddRegular, DeleteRegular, EditRegular, SettingsRegular } from '@fluentui/react-icons';
import { DataTable, Page, PageHeader, Section, StatusBadge, useNotify } from '@hc360/ui';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { createFileRoute } from '@tanstack/react-router';
import { useState, type ReactNode } from 'react';
import { toOptions, useDepartments } from '@/lib/lookups';
import {
  hrApi,
  hrKeys,
  hrQueries,
  type CoverageMinimumDto,
  type RosterRulesDto,
  type RotationPatternDto,
  type SaveRosterRulesRequest,
} from '@/modules/hr/api';
import {
  HR_PERMISSIONS as P,
  RULE_SEVERITIES,
  STAFF_CATEGORIES,
  type RuleSeverity,
  type StaffCategory,
} from '@/modules/hr/labels';
import { ROSTER_NAV } from '@/modules/hr/nav';
import { parseRotationSteps, ruleLimit, ruleScopeLabel } from '@/modules/hr/roster';
import { RequirePermission } from '@/modules/hr/shared/NoAccess';
import { SubNav } from '@/modules/hr/shared/SubNav';
import { Muted, Stack } from '@/modules/hr/shared/layout';

export const Route = createFileRoute('/_app/hr/roster-setup')({
  component: () => (
    <RequirePermission permission={P.rosterManage} what="roster rules, coverage and rotations">
      <RosterSetupPage />
    </RequirePermission>
  ),
});

function RosterSetupPage() {
  return (
    <Page>
      <PageHeader
        title="Rules, coverage and rotations"
        subtitle="What a roster is checked against before it is published, and the patterns that fill a draft"
        icon={<SettingsRegular />}
      />
      <SubNav items={ROSTER_NAV} ariaLabel="Roster" />
      <Stack>
        <RulesSection />
        <CoverageSection />
        <RotationsSection />
      </Stack>
    </Page>
  );
}

/** A small Dialog wrapper for the editors on this page. */
function EditorDialog({
  title,
  busy,
  canSave,
  onSave,
  onClose,
  children,
}: {
  title: string;
  busy: boolean;
  canSave: boolean;
  onSave: () => void;
  onClose: () => void;
  children: ReactNode;
}) {
  return (
    <Dialog open onOpenChange={(_, d) => !d.open && !busy && onClose()}>
      <DialogSurface style={{ maxWidth: 620 }}>
        <DialogBody>
          <DialogTitle>{title}</DialogTitle>
          <DialogContent>
            <Stack>{children}</Stack>
          </DialogContent>
          <DialogActions>
            <Button onClick={onClose} disabled={busy}>
              Cancel
            </Button>
            <Button
              appearance="primary"
              disabled={busy || !canSave}
              icon={busy ? <Spinner size="tiny" aria-hidden /> : undefined}
              onClick={onSave}
            >
              Save
            </Button>
          </DialogActions>
        </DialogBody>
      </DialogSurface>
    </Dialog>
  );
}

// ---------------------------------------------------------------------------------------------------------------- Rules

/**
 * The roster rules (ROS-03): the facility's rules for everyone, and a staff category's own where it differs (doctors
 * on 24-hour calls, say). Each rule Warns (published once acknowledged with a reason) or Blocks (fixed first).
 */
function RulesSection() {
  const rules = useQuery(hrQueries.rosterRules());
  const [editing, setEditing] = useState<RosterRulesDto | null>(null);
  const severity = (value: number | null, unit: string, s: RuleSeverity) =>
    value === null ? 'No limit' : `${value}${unit} (${s === 'Block' ? 'block' : 'warn'})`;

  return (
    <Section
      title="Rules"
      description="Hours default to the Tamil Nadu Shops and Establishments Act (8 a day, 48 a week) as warnings, since 12-hour hospital shifts are common."
      flush
    >
      <DataTable
        ariaLabel="Roster rules"
        rows={rules.data}
        loading={rules.isLoading}
        error={rules.error}
        onRetry={() => void rules.refetch()}
        getRowId={(r) => r.scope}
        onRowClick={(r) => setEditing(r)}
        columns={[
          {
            key: 'scope',
            header: 'Applies to',
            render: (r) => (
              <>
                <Text weight="semibold" block>
                  {ruleScopeLabel(r)}
                </Text>
                {r.category && !r.isSet && <Muted>Follows the rules for everyone</Muted>}
              </>
            ),
          },
          {
            key: 'rest',
            header: 'Rest between shifts',
            render: (r) => severity(r.minimumRestHours, ' h', r.restSeverity),
          },
          { key: 'day', header: 'Most a day', render: (r) => severity(r.maxHoursPerDay, ' h', r.dailySeverity) },
          { key: 'week', header: 'Most a week', render: (r) => severity(r.maxHoursPerWeek, ' h', r.weeklySeverity) },
          {
            key: 'nights',
            header: 'Nights in a row',
            render: (r) => severity(r.maxConsecutiveNights, '', r.nightsSeverity),
          },
          { key: 'leave', header: 'On leave', priority: 'low', render: (r) => r.leaveSeverity },
          {
            key: 'registration',
            header: 'Lapsed registration',
            priority: 'low',
            render: (r) => r.registrationSeverity,
          },
        ]}
        rowActions={(r) => (
          <Button
            size="small"
            icon={<EditRegular />}
            aria-label={`Change the rules for ${ruleScopeLabel(r)}`}
            onClick={() => setEditing(r)}
          />
        )}
      />
      {editing && <RulesDialog rules={editing} onClose={() => setEditing(null)} />}
    </Section>
  );
}

function SeveritySelect({
  value,
  onChange,
  label,
}: {
  value: RuleSeverity;
  onChange: (s: RuleSeverity) => void;
  label: string;
}) {
  return (
    <Select aria-label={label} value={value} onChange={(_, d) => onChange(d.value as RuleSeverity)}>
      {RULE_SEVERITIES.map((s) => (
        <option key={s} value={s}>
          {s === 'Block' ? 'Block: fix before publishing' : 'Warn: publish with a reason'}
        </option>
      ))}
    </Select>
  );
}

function RulesDialog({ rules, onClose }: { rules: RosterRulesDto; onClose: () => void }) {
  const notify = useNotify();
  const queryClient = useQueryClient();
  const [form, setForm] = useState({
    rest: String(rules.minimumRestHours),
    restSeverity: rules.restSeverity,
    day: rules.maxHoursPerDay === null ? '' : String(rules.maxHoursPerDay),
    dailySeverity: rules.dailySeverity,
    week: rules.maxHoursPerWeek === null ? '' : String(rules.maxHoursPerWeek),
    weeklySeverity: rules.weeklySeverity,
    nights: rules.maxConsecutiveNights === null ? '' : String(rules.maxConsecutiveNights),
    nightsSeverity: rules.nightsSeverity,
    leaveSeverity: rules.leaveSeverity,
    registrationSeverity: rules.registrationSeverity,
  });
  const [busy, setBusy] = useState(false);
  const set = (patch: Partial<typeof form>) => setForm((f) => ({ ...f, ...patch }));
  const rest = ruleLimit(form.rest, 0, 24);
  const day = ruleLimit(form.day, 1, 24);
  const week = ruleLimit(form.week, 1, 168);
  const nights = ruleLimit(form.nights, 1, 14);
  const valid = rest.ok && rest.value !== null && day.ok && week.ok && nights.ok;

  const refresh = () => void queryClient.invalidateQueries({ queryKey: hrKeys.roster });

  const save = async () => {
    if (!valid) {
      return;
    }
    const request: SaveRosterRulesRequest = {
      minimumRestHours: rest.value ?? 0,
      restSeverity: form.restSeverity,
      maxHoursPerDay: day.value,
      dailySeverity: form.dailySeverity,
      maxHoursPerWeek: week.value,
      weeklySeverity: form.weeklySeverity,
      maxConsecutiveNights: nights.value,
      nightsSeverity: form.nightsSeverity,
      leaveSeverity: form.leaveSeverity,
      registrationSeverity: form.registrationSeverity,
      // A category following everyone's rules gets its own set: there is no version to send yet.
      version: rules.isSet ? rules.version : null,
    };
    setBusy(true);
    try {
      await hrApi.saveRosterRules(rules.scope, request);
      notify.success('Rules saved', 'Rosters are checked against them from now on.');
      refresh();
      onClose();
    } catch (error) {
      notify.error(error, 'Could not save the rules');
      refresh();
    } finally {
      setBusy(false);
    }
  };

  const clear = async () => {
    setBusy(true);
    try {
      await hrApi.clearRosterRules(rules.scope);
      notify.success('Own rules removed', `${ruleScopeLabel(rules)} follows the rules for everyone again.`);
      refresh();
      onClose();
    } catch (error) {
      notify.error(error, 'Could not remove the rules');
    } finally {
      setBusy(false);
    }
  };

  return (
    <EditorDialog
      title={`Rules for ${ruleScopeLabel(rules)}`}
      busy={busy}
      canSave={valid}
      onSave={() => void save()}
      onClose={onClose}
    >
      {rules.category && !rules.isSet && (
        <Muted block>
          Saving gives {ruleScopeLabel(rules)} its own rules; today it follows the rules for everyone.
        </Muted>
      )}
      <Field
        label="Fewest hours of rest between shifts"
        validationMessage={rest.ok ? undefined : 'Enter 0 to 24.'}
        required
      >
        <Input type="number" min={0} max={24} value={form.rest} onChange={(_, d) => set({ rest: d.value })} />
      </Field>
      <SeveritySelect label="When rest is short" value={form.restSeverity} onChange={(s) => set({ restSeverity: s })} />
      <Field
        label="Most hours in a day"
        hint="Leave empty for no limit."
        validationMessage={day.ok ? undefined : 'Enter 1 to 24.'}
      >
        <Input type="number" min={1} max={24} value={form.day} onChange={(_, d) => set({ day: d.value })} />
      </Field>
      <SeveritySelect
        label="When a day is too long"
        value={form.dailySeverity}
        onChange={(s) => set({ dailySeverity: s })}
      />
      <Field
        label="Most hours in a week (Monday to Sunday)"
        hint="Leave empty for no limit."
        validationMessage={week.ok ? undefined : 'Enter 1 to 168.'}
      >
        <Input type="number" min={1} max={168} value={form.week} onChange={(_, d) => set({ week: d.value })} />
      </Field>
      <SeveritySelect
        label="When a week is too long"
        value={form.weeklySeverity}
        onChange={(s) => set({ weeklySeverity: s })}
      />
      <Field
        label="Most night shifts in a row"
        hint="Leave empty for no limit."
        validationMessage={nights.ok ? undefined : 'Enter 1 to 14.'}
      >
        <Input type="number" min={1} max={14} value={form.nights} onChange={(_, d) => set({ nights: d.value })} />
      </Field>
      <SeveritySelect
        label="When nights run too long"
        value={form.nightsSeverity}
        onChange={(s) => set({ nightsSeverity: s })}
      />
      <Field label="A shift on a day of approved leave">
        <SeveritySelect
          label="A shift on a day of approved leave"
          value={form.leaveSeverity}
          onChange={(s) => set({ leaveSeverity: s })}
        />
      </Field>
      <Field
        label="A shift on a day the council registration has lapsed"
        hint="As a warning, such a shift saves only with the planner's reason; as a block, not at all."
      >
        <SeveritySelect
          label="A shift on a day the council registration has lapsed"
          value={form.registrationSeverity}
          onChange={(s) => set({ registrationSeverity: s })}
        />
      </Field>
      {rules.category && rules.isSet && (
        <Button appearance="subtle" icon={<DeleteRegular />} disabled={busy} onClick={() => void clear()}>
          Use the rules for everyone instead
        </Button>
      )}
    </EditorDialog>
  );
}

// ------------------------------------------------------------------------------------------------------------- Coverage

/** The fewest staff of a category each department needs on a shift every day (ROS-04): "ICU night: 2 staff nurses". */
function CoverageSection() {
  const notify = useNotify();
  const queryClient = useQueryClient();
  const minimums = useQuery(hrQueries.coverageMinimums());
  const [editing, setEditing] = useState<CoverageMinimumDto | 'new' | null>(null);
  const [busy, setBusy] = useState<string | null>(null);

  const remove = async (minimum: CoverageMinimumDto) => {
    setBusy(minimum.id);
    try {
      await hrApi.deleteCoverageMinimum(minimum.id);
      notify.success('Minimum removed');
      void queryClient.invalidateQueries({ queryKey: hrKeys.roster });
    } catch (error) {
      notify.error(error, 'Could not remove the minimum');
    } finally {
      setBusy(null);
    }
  };

  return (
    <Section
      title="Coverage minimums"
      description="Days below a minimum show on the month board, and publishing them needs a reason."
      actions={
        <Button icon={<AddRegular />} onClick={() => setEditing('new')}>
          Add minimum
        </Button>
      }
      flush
    >
      <DataTable
        ariaLabel="Coverage minimums"
        rows={minimums.data}
        loading={minimums.isLoading}
        error={minimums.error}
        onRetry={() => void minimums.refetch()}
        getRowId={(m) => m.id}
        emptyTitle="No minimums"
        emptyDescription="Add the fewest staff each department needs on a shift, e.g. ICU night: 2 nurses."
        columns={[
          { key: 'department', header: 'Department', render: (m) => m.departmentName ?? '—' },
          { key: 'shift', header: 'Shift', render: (m) => m.shiftCode ?? '—' },
          { key: 'category', header: 'Staff', render: (m) => m.category },
          { key: 'minimum', header: 'At least', render: (m) => m.minimum },
        ]}
        rowActions={(m) => (
          <span style={{ display: 'inline-flex', gap: 4 }}>
            <Button size="small" icon={<EditRegular />} disabled={busy !== null} onClick={() => setEditing(m)}>
              Change
            </Button>
            <Button size="small" icon={<DeleteRegular />} disabled={busy !== null} onClick={() => void remove(m)}>
              Remove
            </Button>
          </span>
        )}
      />
      {editing && <CoverageDialog minimum={editing === 'new' ? null : editing} onClose={() => setEditing(null)} />}
    </Section>
  );
}

function CoverageDialog({ minimum, onClose }: { minimum: CoverageMinimumDto | null; onClose: () => void }) {
  const notify = useNotify();
  const queryClient = useQueryClient();
  const departments = useDepartments();
  const shifts = useQuery(hrQueries.shifts());
  const [departmentId, setDepartmentId] = useState(minimum?.departmentId ?? '');
  const [shiftId, setShiftId] = useState(minimum?.shiftId ?? '');
  const [category, setCategory] = useState<StaffCategory>(minimum?.category ?? 'Nursing');
  const [count, setCount] = useState(String(minimum?.minimum ?? 1));
  const [busy, setBusy] = useState(false);
  const parsed = ruleLimit(count, 1, 50);
  const valid = parsed.ok && parsed.value !== null && (minimum !== null || (departmentId !== '' && shiftId !== ''));

  const save = async () => {
    if (!valid || parsed.value === null) {
      return;
    }
    setBusy(true);
    try {
      if (minimum) {
        await hrApi.updateCoverageMinimum(minimum.id, parsed.value, minimum.version);
      } else {
        await hrApi.createCoverageMinimum({ departmentId, shiftId, category, minimum: parsed.value });
      }
      notify.success('Minimum saved');
      void queryClient.invalidateQueries({ queryKey: hrKeys.roster });
      onClose();
    } catch (error) {
      notify.error(error, 'Could not save the minimum');
    } finally {
      setBusy(false);
    }
  };

  return (
    <EditorDialog
      title={
        minimum
          ? `${minimum.departmentName ?? ''} ${minimum.shiftCode ?? ''}: ${minimum.category}`
          : 'Add a coverage minimum'
      }
      busy={busy}
      canSave={valid}
      onSave={() => void save()}
      onClose={onClose}
    >
      {!minimum && (
        <>
          <Field label="Department" required>
            <Select value={departmentId} onChange={(_, d) => setDepartmentId(d.value)}>
              <option value="">Choose</option>
              {toOptions(departments.data).map((o) => (
                <option key={o.value} value={o.value}>
                  {o.label}
                </option>
              ))}
            </Select>
          </Field>
          <Field label="Shift" required>
            <Select value={shiftId} onChange={(_, d) => setShiftId(d.value)}>
              <option value="">Choose</option>
              {(shifts.data ?? []).map((s) => (
                <option key={s.id} value={s.id}>
                  {s.code} {s.name}
                </option>
              ))}
            </Select>
          </Field>
          <Field label="Staff category" required>
            <Select value={category} onChange={(_, d) => setCategory(d.value as StaffCategory)}>
              {STAFF_CATEGORIES.map((c) => (
                <option key={c} value={c}>
                  {c}
                </option>
              ))}
            </Select>
          </Field>
        </>
      )}
      <Field
        label="At least this many on the shift every day"
        validationMessage={parsed.ok ? undefined : 'Enter 1 to 50.'}
        required
      >
        <Input type="number" min={1} max={50} value={count} onChange={(_, d) => setCount(d.value)} />
      </Field>
    </EditorDialog>
  );
}

// ------------------------------------------------------------------------------------------------------------ Rotations

/** Repeating sequences of shift codes (ROS-05), applied to a draft period from the month board. */
function RotationsSection() {
  const notify = useNotify();
  const queryClient = useQueryClient();
  const rotations = useQuery(hrQueries.rotations(true));
  const [editing, setEditing] = useState<RotationPatternDto | 'new' | null>(null);
  const [busy, setBusy] = useState<string | null>(null);

  const remove = async (pattern: RotationPatternDto) => {
    setBusy(pattern.id);
    try {
      await hrApi.deleteRotation(pattern.id);
      notify.success('Rotation removed');
      void queryClient.invalidateQueries({ queryKey: hrKeys.roster });
    } catch (error) {
      notify.error(error, 'Could not remove the rotation');
    } finally {
      setBusy(null);
    }
  };

  return (
    <Section
      title="Rotation patterns"
      description="A repeating sequence of shift codes, e.g. MOR MOR EVE EVE NGT NGT OFF OFF; apply one to a draft period from the month board."
      actions={
        <Button icon={<AddRegular />} onClick={() => setEditing('new')}>
          Add rotation
        </Button>
      }
      flush
    >
      <DataTable
        ariaLabel="Rotation patterns"
        rows={rotations.data}
        loading={rotations.isLoading}
        error={rotations.error}
        onRetry={() => void rotations.refetch()}
        getRowId={(r) => r.id}
        emptyTitle="No rotations"
        emptyDescription="Add a pattern of shift codes that repeats."
        columns={[
          { key: 'name', header: 'Name', render: (r) => <Text weight="semibold">{r.name}</Text> },
          { key: 'steps', header: 'Steps', render: (r) => r.steps.join(' ') },
          { key: 'length', header: 'Repeats every', priority: 'low', render: (r) => `${r.steps.length} day(s)` },
          {
            key: 'active',
            header: 'Status',
            render: (r) => (
              <StatusBadge status={r.isActive ? 'Active' : 'Inactive'} tone={r.isActive ? 'success' : 'informative'} />
            ),
          },
        ]}
        rowActions={(r) => (
          <span style={{ display: 'inline-flex', gap: 4 }}>
            <Button size="small" icon={<EditRegular />} disabled={busy !== null} onClick={() => setEditing(r)}>
              Change
            </Button>
            <Button size="small" icon={<DeleteRegular />} disabled={busy !== null} onClick={() => void remove(r)}>
              Remove
            </Button>
          </span>
        )}
      />
      {editing && <RotationDialog pattern={editing === 'new' ? null : editing} onClose={() => setEditing(null)} />}
    </Section>
  );
}

function RotationDialog({ pattern, onClose }: { pattern: RotationPatternDto | null; onClose: () => void }) {
  const notify = useNotify();
  const queryClient = useQueryClient();
  const shifts = useQuery(hrQueries.shifts());
  const [name, setName] = useState(pattern?.name ?? '');
  const [stepsText, setStepsText] = useState(pattern?.steps.join(' ') ?? '');
  const [isActive, setIsActive] = useState(pattern?.isActive ?? true);
  const [busy, setBusy] = useState(false);
  const steps = parseRotationSteps(stepsText);
  const known = new Set((shifts.data ?? []).map((s) => s.code.toUpperCase()));
  const unknown = shifts.data ? steps.filter((s) => s !== 'OFF' && !known.has(s)) : [];
  const valid = name.trim().length > 0 && steps.length > 0 && steps.length <= 56 && unknown.length === 0;

  const save = async () => {
    setBusy(true);
    try {
      await hrApi.saveRotation(pattern?.id ?? null, {
        name: name.trim(),
        steps,
        isActive,
        version: pattern?.version ?? null,
      });
      notify.success('Rotation saved');
      void queryClient.invalidateQueries({ queryKey: hrKeys.roster });
      onClose();
    } catch (error) {
      notify.error(error, 'Could not save the rotation');
    } finally {
      setBusy(false);
    }
  };

  return (
    <EditorDialog
      title={pattern ? `Rotation: ${pattern.name}` : 'Add a rotation'}
      busy={busy}
      canSave={valid}
      onSave={() => void save()}
      onClose={onClose}
    >
      <Field label="Name" required>
        <Input value={name} maxLength={100} onChange={(_, d) => setName(d.value)} />
      </Field>
      <Field
        label="Steps, one a day"
        hint={`Shift codes (${(shifts.data ?? []).map((s) => s.code).join(', ') || 'none yet'}) or OFF for a week off, separated by spaces.`}
        validationMessage={unknown.length > 0 ? `No shift has the code ${unknown.join(', ')}.` : undefined}
        required
      >
        <Input value={stepsText} onChange={(_, d) => setStepsText(d.value)} />
      </Field>
      <Switch label="In use" checked={isActive} onChange={(_, d) => setIsActive(d.checked)} />
    </EditorDialog>
  );
}
