# Managing organizers

An organizer is a tenant: every event and audit record belongs to one. The service takes the caller's
organizer from the `tenant_id` claim of their credential and serves the request only if that organizer
is on the `organizers` list and `Active` (FR-109). There is no API for the list: operators change it
with the SQL below, run through the deployment's reviewed database change process (a versioned script
or a later migration), never ad hoc against production (FR-128).

The organizer ID **must equal** the value the identity provider puts in the `tenant_id` claim for that
organizer's users. Any GUID version is accepted.

## Add an organizer

```sql
INSERT INTO organizers (id, name, status, version, created_at, created_by, updated_at, updated_by)
VALUES ('<tenant_id GUID>', '<Organizer name, 1–200 characters>', 'Active', 1, now(), '<operator>', now(), '<operator>');
```

## Rename an organizer

```sql
UPDATE organizers
SET name = '<New name>', version = version + 1, updated_at = now(), updated_by = '<operator>'
WHERE id = '<tenant_id GUID>';
```

## Suspend an organizer

```sql
UPDATE organizers
SET status = 'Suspended', version = version + 1, updated_at = now(), updated_by = '<operator>'
WHERE id = '<tenant_id GUID>';
```

## Reactivate an organizer

```sql
UPDATE organizers
SET status = 'Active', version = version + 1, updated_at = now(), updated_by = '<operator>'
WHERE id = '<tenant_id GUID>';
```

## What to expect

- Suspension and reactivation apply on the organizer's **next request**, with no restart: the service
  reads the organizer's status on every request and does not cache it (research R27).
- A suspended organizer's users get `403 Forbidden` on every organizer operation. The response is the
  same as for a missing permission and reveals nothing else.
- Suspension changes no data. Events, audit records and every other row stay as they are and are
  served again after reactivation.
- An organizer that owns events or audit records cannot be deleted: the foreign keys
  `fk_events_organizers_tenant_id` and `fk_audit_records_organizers_tenant_id` (`ON DELETE RESTRICT`)
  refuse it. Suspend it instead.
- `status` accepts only `Active` and `Suspended` (`ck_organizers_status`).

## Organizers that exist after the feature 002 migration

`AddOrganizersAndAuditTrail` registers `0193f1d2-0000-7000-8000-000000000001` as `Default organizer`
(the feature 001 default) and one `Organizer <id>` for every other organizer ID found in `events`, all
`Active`. Rename them with the statement above. Development and Testing also seed
`Second demo organizer` (`…0002`, active) and `Suspended demo organizer` (`…0003`, suspended).
