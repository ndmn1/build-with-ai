# Contract delta: Events API v1

**Feature**: 003-venues-ticket-types

Changes to [001 events-api.md](../../001-foundation-events-crud/contracts/events-api.md). Everything
not listed here is unchanged (FR-209): fields, rules, status codes, permissions (`events:read`,
`events:write`) and the soft delete.

## `EventResponse`: new `venue` field

```json
{
  "id": "0193f1d2-5eed-7000-8000-000000000001",
  "title": "Spring Jazz Night",
  "description": "An evening of live jazz.",
  "startsAt": "2027-03-01T12:00:00Z",
  "endsAt": "2027-03-01T15:00:00Z",
  "venue": { "id": "0193f3b0-2a1b-7c3d-8e4f-5a6b7c8d9e01", "name": "Riverside Hall" },
  "version": 3,
  "createdAt": "...", "createdBy": "...", "updatedAt": "...", "updatedBy": "..."
}
```

`venue` is `null` when the event has no venue, which is the case for every event created before
this feature (FR-211).

## Create and update: new optional `venueId`

| Field | Rules |
|---|---|
| `venueId` | optional GUID; `null` or missing = no venue. Must be a venue of the caller's organizer. |

`PUT` is still a full replace. An update without `venueId` **removes** the venue.

| New outcome | Status | `errors` key / detail |
|---|---|---|
| Venue does not exist or belongs to another organizer (same response for both) | 400 | `venueId`: "Venue not found." |
| Event's tickets offered exceed the new venue's capacity (update) | 400 | `venueId`: "The event offers 800 tickets but the venue holds 500." |
| New `endsAt` is before a ticket type's sales end (update) | 400 | `endsAt`: "End can't be before the sales end of ticket type 'Early bird'." |
| New `endsAt` is at or before the sales start of a ticket type that has no sales end (update) | 400 | `endsAt`: "End must be after the sales start of ticket type 'Early bird'." |

Changing ticket types never changes the event's `version`. A concurrent event update and ticket
type change therefore don't conflict, and the capacity rule is still enforced.

## List: new `venueId` filter

| Query parameter | Type | Rules |
|---|---|---|
| `venueId` | GUID | Only events at this venue. An unknown or foreign venue ID returns an empty list, not an error. |

The allow-list becomes `page`, `pageSize`, `title`, `startsFrom`, `startsTo`, `venueId`, `sort`.

## Audit

`event.updated` lists `venueId` among the changed fields when the venue is set, changed or removed
(FR-223), with the old and new venue IDs (`null` for none).
