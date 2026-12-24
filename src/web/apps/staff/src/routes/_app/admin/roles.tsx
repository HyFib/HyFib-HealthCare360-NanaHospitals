import {
  Accordion,
  AccordionHeader,
  AccordionItem,
  AccordionPanel,
  Badge,
  Button,
  Caption1,
  Checkbox,
  DrawerBody,
  DrawerFooter,
  DrawerHeader,
  DrawerHeaderTitle,
  Field,
  Input,
  makeStyles,
  MessageBar,
  MessageBarBody,
  OverlayDrawer,
  SearchBox,
  Spinner,
  Switch,
  Text,
  Textarea,
  tokens,
} from '@fluentui/react-components';
import { AddRegular, DeleteRegular, DismissRegular } from '@fluentui/react-icons';
import { humanize, isApiError, useSession } from '@hc360/core';
import {
  CloseRequestScope,
  ConfirmDialog,
  DataTable,
  ErrorState,
  Page,
  PageHeader,
  Section,
  useCloseRequests,
  useNotify,
  useUnsavedChanges,
  useValuesChanged,
} from '@hc360/ui';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { createFileRoute } from '@tanstack/react-router';
import { useMemo, useState } from 'react';
import { api } from '@/lib/api';
import { usePermission } from '@/lib/permissions';
import {
  adminQueries,
  askedForApproval,
  setRoleActive,
  turnOffRoleQuestion,
  turnOnRoleQuestion,
  type PermissionGroup,
  type RoleDetail,
  type RoleListItem,
} from '@/modules/admin/api';
import { PendingGrantNotice } from '@/modules/admin/PendingGrantNotice';

export const Route = createFileRoute('/_app/admin/roles')({
  component: RolesPage,
});

const useStyles = makeStyles({
  muted: { color: tokens.colorNeutralForeground3 },
  form: { display: 'flex', flexDirection: 'column', gap: '12px' },
  permission: { display: 'flex', flexDirection: 'column', paddingLeft: '4px' },
  groupHeader: { display: 'flex', justifyContent: 'space-between', width: '100%', gap: '8px', alignItems: 'center' },
  dialogBody: { display: 'flex', flexDirection: 'column', gap: '12px' },
});

function RolesPage() {
  const canManage = usePermission('admin.roles.manage');
  const roles = useQuery(adminQueries.roles());
  const [editing, setEditing] = useState<string | 'new' | null>(null);
  const [switching, setSwitching] = useState<{ role: RoleListItem; on: boolean } | null>(null);

  return (
    <Page>
      <PageHeader
        title="Roles and permissions"
        subtitle="A role is a named set of permissions. Give users roles, not individual permissions. Turn a role off to take what it gives from everyone who holds it."
        actions={
          canManage && (
            <Button appearance="primary" icon={<AddRegular />} onClick={() => setEditing('new')}>
              New role
            </Button>
          )
        }
      />
      <Section flush>
        <DataTable
          ariaLabel="Roles"
          rows={roles.data}
          loading={roles.isLoading}
          error={roles.error}
          onRetry={() => void roles.refetch()}
          getRowId={(r) => r.id}
          onRowClick={(r) => setEditing(r.id)}
          columns={[
            {
              key: 'name',
              header: 'Role',
              render: (r) => (
                <span style={{ display: 'inline-flex', gap: 8, alignItems: 'center' }}>
                  <Text weight="semibold">{r.name}</Text>
                  {r.isSystem && (
                    <Badge appearance="outline" size="small">
                      Built-in
                    </Badge>
                  )}
                </span>
              ),
            },
            { key: 'description', header: 'Description', priority: 'low', render: (r) => r.description ?? '—' },
            { key: 'permissions', header: 'Permissions', width: 120, render: (r) => r.permissionCount },
            { key: 'users', header: 'Users', width: 90, render: (r) => r.userCount },
            {
              key: 'active',
              header: 'In use',
              width: 110,
              render: (r) => (
                // The switch is in a row that opens the role: using it changes the switch only.
                <span onClick={(event) => event.stopPropagation()} onKeyDown={(event) => event.stopPropagation()}>
                  <Switch
                    checked={r.isActive}
                    disabled={!canManage || !r.canTurnOff}
                    label={r.isActive ? 'On' : 'Off'}
                    aria-label={`${r.name} in use`}
                    onChange={(_, data) => setSwitching({ role: r, on: data.checked })}
                  />
                </span>
              ),
            },
          ]}
        />
      </Section>
      {editing && (
        <RoleDrawer
          roleId={editing === 'new' ? null : editing}
          readOnly={!canManage}
          onClose={() => setEditing(null)}
        />
      )}
      {switching && <RoleSwitchDialog role={switching.role} on={switching.on} onClose={() => setSwitching(null)} />}
    </Page>
  );
}

/**
 * Whether what the signed-in user adds to a role is given as soon as they save it: they may approve grants, and do not
 * hold the role, which would be giving themselves access. Otherwise it waits for another administrator. The server decides
 * it again on every save.
 */
function useGivesAlone(roleName: string | null): boolean {
  const mayApprove = usePermission('admin.grants.approve');
  const holdsIt = useSession((s) => roleName !== null && (s.user?.roles.includes(roleName) ?? false));
  return mayApprove && !holdsIt;
}

/**
 * Asks before a role is turned off (who loses what, and who is left with nothing) or back on, with a reason for the audit
 * trail. Off applies at once; so does on, by an administrator who may approve grants, and otherwise it waits for one, who
 * reads the reason.
 */
function RoleSwitchDialog({ role, on, onClose }: { role: RoleListItem; on: boolean; onClose: () => void }) {
  const styles = useStyles();
  const notify = useNotify();
  const queryClient = useQueryClient();
  const [reason, setReason] = useState('');
  const givesAlone = useGivesAlone(role.name);
  const question = on ? turnOnRoleQuestion(role, givesAlone) : turnOffRoleQuestion(role, givesAlone);

  const change = useMutation({
    mutationFn: () => setRoleActive(role.id, on, role.version, reason.trim() || null),
    onSuccess: (result) => {
      const asked = askedForApproval(result);
      if (asked) {
        notify.success(
          'Asked for approval',
          `${asked.summary}. Another administrator who may approve grants decides it.`,
        );
      } else if (on) {
        notify.success('Role turned on', `${role.name} gives the people who hold it what it holds again.`);
      } else {
        notify.success(
          'Role turned off',
          `${role.name} gives the people who hold it nothing until it is turned back on.`,
        );
      }
      void queryClient.invalidateQueries({ queryKey: ['admin'] });
      void queryClient.invalidateQueries({ queryKey: ['approvals'] });
      onClose();
    },
    onError: (error) => {
      notify.error(error, on ? 'Could not turn the role on' : 'Could not turn the role off');
      if (isApiError(error) && error.isConflict) {
        // Someone changed the role meanwhile, or already asked to turn it on: show the roles as they are now.
        void queryClient.invalidateQueries({ queryKey: ['admin'] });
      }
      onClose();
    },
  });

  return (
    <ConfirmDialog
      open
      title={question.title}
      confirmLabel={question.confirmLabel}
      destructive={!on}
      busy={change.isPending}
      onConfirm={() => change.mutate()}
      onCancel={onClose}
    >
      <div className={styles.dialogBody}>
        <Text block>{question.body}</Text>
        <Field label={on && !givesAlone ? 'Reason, for the approver' : 'Reason'} hint="Kept in the audit trail.">
          <Textarea value={reason} onChange={(_, d) => setReason(d.value)} rows={2} maxLength={500} />
        </Field>
      </div>
    </ConfirmDialog>
  );
}

function RoleDrawer({ roleId, readOnly, onClose }: { roleId: string | null; readOnly: boolean; onClose: () => void }) {
  const role = useQuery({ ...adminQueries.role(roleId ?? ''), enabled: roleId !== null });
  const groups = useQuery(adminQueries.permissions());
  const error = role.error ?? groups.error;
  const ready = (roleId === null || role.data) && groups.data;

  const closing = useCloseRequests({ onClose });
  // A dialog moves focus to its first control when it opens, and one with nothing to focus is hidden from assistive
  // technology, and stays hidden when its content comes. So the drawer has a title and a close button while it waits
  // for the role, as it has once the form is there.
  return (
    <OverlayDrawer open position="end" size="large" onOpenChange={closing.onOpenChange}>
      {ready ? (
        <CloseRequestScope value={closing}>
          <RoleForm role={role.data ?? null} groups={groups.data} readOnly={readOnly} onClose={onClose} />
        </CloseRequestScope>
      ) : (
        <>
          <DrawerHeader>
            <DrawerHeaderTitle
              action={<Button appearance="subtle" icon={<DismissRegular />} aria-label="Close" onClick={onClose} />}
            >
              {roleId === null ? 'New role' : 'Role'}
            </DrawerHeaderTitle>
          </DrawerHeader>
          <DrawerBody>
            {error ? <ErrorState error={error} title="Could not load the role" /> : <Spinner label="Loading…" />}
          </DrawerBody>
        </>
      )}
    </OverlayDrawer>
  );
}

function RoleForm({
  role,
  groups,
  readOnly,
  onClose,
}: {
  role: RoleDetail | null;
  groups: PermissionGroup[];
  readOnly: boolean;
  onClose: () => void;
}) {
  const styles = useStyles();
  const notify = useNotify();
  const queryClient = useQueryClient();
  const [name, setName] = useState(role?.name ?? '');
  const [description, setDescription] = useState(role?.description ?? '');
  const givesAlone = useGivesAlone(role?.name ?? null) && !readOnly;
  // Permissions waiting for approval are shown as given: saving the role gives them, or asks for nothing twice.
  const [selected, setSelected] = useState<Set<string>>(
    () => new Set([...(role?.permissions ?? []), ...(role?.pendingGrant?.permissions ?? [])]),
  );
  const [reason, setReason] = useState('');
  const pending = role?.pendingGrant;
  // The role as the form was filled: it is read again in the background, and a newer version must not be sent with
  // these choices (REL-04). Opening the role again fills it afresh.
  const [loadedVersion] = useState(role?.version ?? null);
  const [filter, setFilter] = useState('');
  const [confirmDelete, setConfirmDelete] = useState(false);
  const isWildcard = selected.has('*');
  const locked = readOnly || isWildcard;

  const visibleGroups = useMemo(() => {
    const term = filter.trim().toLowerCase();
    if (!term) {
      return groups;
    }
    return groups
      .map((g) => ({
        ...g,
        permissions: g.permissions.filter((p) => `${p.name} ${p.description} ${g.group}`.toLowerCase().includes(term)),
      }))
      .filter((g) => g.permissions.length > 0);
  }, [groups, filter]);

  const toggle = (permission: string, on: boolean) =>
    setSelected((current) => {
      const next = new Set(current);
      if (on) {
        next.add(permission);
      } else {
        next.delete(permission);
      }
      return next;
    });

  const toggleGroup = (group: PermissionGroup, on: boolean) =>
    setSelected((current) => {
      const next = new Set(current);
      group.permissions.forEach((p) => (on ? next.add(p.name) : next.delete(p.name)));
      return next;
    });

  const invalidate = () => void queryClient.invalidateQueries({ queryKey: ['admin'] });

  const save = useMutation({
    mutationFn: () => {
      const body = {
        name: name.trim(),
        description: description.trim() || null,
        permissions: [...selected],
        version: loadedVersion,
        reason: reason.trim() || null,
      };
      return role ? api.put(`/api/v1/admin/roles/${role.id}`, body) : api.post('/api/v1/admin/roles', body);
    },
    onSuccess: (result) => {
      // Permissions added by someone who does not give access alone wait for an administrator who may approve grants.
      const asked =
        askedForApproval(result) ??
        (result && typeof result === 'object' && 'pendingGrant' in result && (result as RoleDetail).pendingGrant
          ? { summary: `Permissions for the role ${name.trim()}` }
          : null);
      if (asked) {
        notify.success(
          'Asked for approval',
          `${asked.summary}. Another administrator who may approve grants decides it.`,
        );
      } else {
        notify.success('Role saved', 'Users with this role get the new permissions within two minutes.');
      }
      invalidate();
      void queryClient.invalidateQueries({ queryKey: ['approvals'] });
      onClose();
    },
    onError: (error) => {
      notify.error(error, 'Could not save the role');
      if (isApiError(error) && error.code === 'concurrency') {
        // Someone else saved the role meanwhile: opened again, it shows their version.
        invalidate();
      }
    },
  });

  const remove = useMutation({
    mutationFn: () => api.delete(`/api/v1/admin/roles/${role!.id}`),
    onSuccess: () => {
      notify.success('Role deleted');
      invalidate();
      onClose();
    },
    onError: (error) => {
      setConfirmDelete(false);
      notify.error(error, 'Could not delete the role');
    },
  });

  const guard = useUnsavedChanges({
    dirty: useValuesChanged({ name, description, selected }),
    busy: save.isPending || remove.isPending,
    onClose,
  });

  return (
    <>
      <DrawerHeader>
        <DrawerHeaderTitle
          action={
            <Button appearance="subtle" icon={<DismissRegular />} aria-label="Close" onClick={guard.requestClose} />
          }
        >
          {role ? role.name : 'New role'}
        </DrawerHeaderTitle>
      </DrawerHeader>
      <DrawerBody>
        <div className={styles.form}>
          <Field label="Name" required>
            <Input
              value={name}
              onChange={(_, d) => setName(d.value)}
              disabled={readOnly || role?.isSystem}
              maxLength={100}
            />
          </Field>
          <Field label="Description">
            <Textarea
              value={description}
              onChange={(_, d) => setDescription(d.value)}
              disabled={readOnly}
              rows={2}
              maxLength={500}
            />
          </Field>
          {role && !role.isActive && (
            <MessageBar intent="warning">
              <MessageBarBody>
                This role is turned off: it gives the people who hold it nothing, while it stays theirs. Turn it back on
                from the list of roles.
              </MessageBarBody>
            </MessageBar>
          )}
          {role?.pendingActivation && (
            <PendingGrantNotice
              approvalId={role.pendingActivation.approvalId}
              what="Turning the role back on"
              requestedBy={role.pendingActivation.requestedBy}
              requestedAt={role.pendingActivation.requestedAt}
              decides={givesAlone ? 'Turn it on from the list of roles to give it back now.' : undefined}
            />
          )}
          {pending && (
            <PendingGrantNotice
              approvalId={pending.approvalId}
              what={`Permissions ${pending.permissions.join(', ')}`}
              requestedBy={pending.requestedBy}
              requestedAt={pending.requestedAt}
              decides={givesAlone ? 'They are ticked below: save the role to give them now.' : undefined}
            />
          )}
          {!readOnly && !isWildcard && (
            <Field
              label={givesAlone ? 'Reason' : 'Reason, for the approver'}
              hint={
                givesAlone
                  ? 'Why the role needs the permissions you add. They are given when you save, and the reason is kept in the audit trail.'
                  : 'Why the role needs the permissions you add. Added permissions wait for another administrator who may approve grants.'
              }
            >
              <Textarea value={reason} onChange={(_, d) => setReason(d.value)} rows={2} maxLength={500} />
            </Field>
          )}
          {isWildcard ? (
            <MessageBar intent="info">
              <MessageBarBody>This role has every permission, including ones added in future updates.</MessageBarBody>
            </MessageBar>
          ) : (
            <>
              <Field label={`Permissions (${selected.size} selected)`}>
                <SearchBox value={filter} onChange={(_, d) => setFilter(d.value)} placeholder="Filter permissions" />
              </Field>
              <Accordion multiple collapsible>
                {visibleGroups.map((group) => {
                  const count = group.permissions.filter((p) => selected.has(p.name)).length;
                  return (
                    <AccordionItem key={group.group} value={group.group}>
                      <AccordionHeader>
                        <span className={styles.groupHeader}>
                          <Text weight="semibold">{humanize(group.group)}</Text>
                          <Caption1 className={styles.muted}>
                            {count} of {group.permissions.length}
                          </Caption1>
                        </span>
                      </AccordionHeader>
                      <AccordionPanel>
                        {!locked && (
                          <Checkbox
                            label="Select all"
                            checked={count === group.permissions.length ? true : count > 0 ? 'mixed' : false}
                            onChange={(_, d) => toggleGroup(group, d.checked === true)}
                          />
                        )}
                        {group.permissions.map((p) => (
                          <Checkbox
                            key={p.name}
                            disabled={locked}
                            checked={selected.has(p.name)}
                            onChange={(_, d) => toggle(p.name, d.checked === true)}
                            label={
                              <span className={styles.permission}>
                                <Text>{p.description}</Text>
                                <Caption1 className={styles.muted}>{p.name}</Caption1>
                              </span>
                            }
                          />
                        ))}
                      </AccordionPanel>
                    </AccordionItem>
                  );
                })}
              </Accordion>
            </>
          )}
        </div>
      </DrawerBody>
      {!readOnly && (
        <DrawerFooter>
          <Button
            appearance="primary"
            disabled={!name.trim() || save.isPending || isWildcard}
            onClick={() => save.mutate()}
          >
            Save
          </Button>
          <Button onClick={guard.requestClose}>Cancel</Button>
          {role && !role.isSystem && (
            <Button
              appearance="subtle"
              icon={<DeleteRegular />}
              onClick={() => setConfirmDelete(true)}
              style={{ marginLeft: 'auto' }}
            >
              Delete
            </Button>
          )}
        </DrawerFooter>
      )}
      <ConfirmDialog
        open={confirmDelete}
        title={`Delete the role "${role?.name}"?`}
        confirmLabel="Delete"
        destructive
        busy={remove.isPending}
        onConfirm={() => remove.mutate()}
        onCancel={() => setConfirmDelete(false)}
      >
        Users who have only this role will lose access to the screens it allowed.
      </ConfirmDialog>
      {guard.dialogs}
    </>
  );
}
