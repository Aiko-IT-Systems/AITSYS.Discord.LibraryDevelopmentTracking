# Discord Library Development Tracking

A Discord bot and Activity for tracking which libraries support Discord API features and when that support ships.

## Features

- Track implementation status, notes, and edit history for each library.
- Follow GitHub pull requests and find the first published release that includes a change.
- Manage trackers, libraries, and the test bot registry from the Activity.
- Import test bots from a server and assign maintainers when new bots join.
- Publish selected trackers in a public catalogue.
- Showcase commands

Licensed under [AGPL-3.0-or-later](LICENSE.md). See the [license notices](LICENSE_NOTICE.md).

### Bot request DMs

Both settings in `discord_config` are off by default. To opt in:

- Set `bot_request_admin_dm_user_id` to **one** consenting administrator’s Discord user ID for new-request notices. This does not notify any roles or other admins.
- Set `bot_request_requester_dms` to `true` for decision DMs and **Send update** in **Admin → Bot Requests**. The update goes to the account that submitted the request, leaves it pending, and is not saved in request history.

Approvals and declines are saved before any DM is attempted. The DM shows the original request and the decision reason already visible in Manage Apps. Reviewer and bot names and images use cached Discord profiles when available. A blocked or unconfirmed DM does not undo a decision. Update DMs are best-effort, have no automatic retry, and are not an inbox or an audit trail. Preview can exercise **Send update** without sending any Discord message.

### Private Docs collections

With the private Docs service enabled, open **Admin → Docs Collections** to save a ZIP, then choose its collection in **Admin → Servers → Activity → Docs source**. A collection is visible to members with the User role configured for that server. Regular Tracker Docs still require unpublished Tracker access. Collections do not have Git diffs. **Tracker Docs (default)** restores the existing Git-backed view.

Place all files directly at the root of the ZIP. Pages are UTF-8 Markdown or MDX with numbered names (for example, `01-overview.mdx` and `02-getting-started.md`); numeric prefixes determine the order. Images may be WebP, PNG, JPEG, or GIF, referenced by filename. The ZIP limit is 16 MiB. Keep private documents out of the repository.

Collection pages and images live in the Docs service’s `tracker-docs-collections` Docker volume; guild assignments live in PostgreSQL. Back up the volume and database together; do not remove the volume to rebuild the service.

For local Discord Test Mode, set `TRACKER_PREVIEW_DOCS=1` before running `npm run dev:preview` from `src`. This adds a private, collections-only sidecar and a separate preview volume. The primary server’s collection is used in the authenticated design-admin preview.
