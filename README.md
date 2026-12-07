# Discord Library Development Tracking

A Discord bot and Activity for tracking which libraries support Discord API features and when that support ships.

## Features

- Track implementation status, notes, and edit history for each library.
- Follow GitHub pull requests and find the first published release that includes a change.
- Manage trackers, libraries, and the test bot registry from the Activity.
- Import test bots from a server and assign maintainers when new bots join.
- Publish selected trackers in a public catalogue.

## Source layout

The C# source is organized by responsibility:

- `src/Commands` and `src/Handlers`: Discord commands and event/interaction handlers.
- `src/Routes` and `src/Hosting`: HTTP endpoints and the Activity web host.
- `src/Services`: application logic, external clients, caching, and background jobs.
- `src/Entities` and `src/Contracts`: persisted models, configuration, and request/response types.
- `src/Data` and `src/Migrations`: EF Core contexts, mappings, and migrations.
- `src/Helpers`: shared parsing, formatting, and small policy helpers.

Licensed under [AGPL-3.0-or-later](LICENSE.md). See the [license notices](LICENSE_NOTICE.md).
