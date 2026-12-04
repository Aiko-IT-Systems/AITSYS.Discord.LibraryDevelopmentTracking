# AITSYS.Discord.LibraryDevelopmentTracking

This is a .NET Discord bot and Activity for tracking Discord library implementations of Discord API features. PostgreSQL is the source of truth; the dashboard can import the current Notion trackers once during cutover.

## Note

Notion is retained as a one-time import source for existing tracker data. Normal reads, pull request updates, and release history are stored in PostgreSQL.

## Features

- **Discord Bot Integration**: Connects to Discord and responds to commands and interactions.
- **PostgreSQL tracker**: Stores features, libraries, implementation states, pull requests, releases, and status history.
- **Implementation audit history**: Records library edits and GitHub-driven status changes with actor and timestamp; library developers can view the history for libraries they can edit.
- **Manual tracking**: Supports manual statuses and optional GitHub commit references for libraries without pull-request or release automation.
- **Public catalogue**: `/public/` on the Activity host shows only explicitly public features through a dedicated PostgreSQL read-only role and restricted database view.
- **GitHub polling**: Uses an authenticated Octokit.NET client to refresh pull request draft/open/merged state.
- **Redis cache**: Required at startup. Redis serves cached Activity summaries, public catalogue summary/statistics, feature details, and pending-work projections; PostgreSQL remains authoritative and changes invalidate the affected cached datasets.
- **Notion migration**: Staff can run a one-time import from configured Notion trackers into an empty database.
- **Application Commands**: Supports Discord slash commands for user interaction.
- **Configurable**: Uses a JSON configuration file for easy setup.

## Project Structure `src`

<details>

<summary>Structure</summary>	
 
- `Program.cs`: Entry point for the application.
- `DiscordBot.cs`: Main bot logic and Discord client setup.
- `ApplicationCommands.cs`: Implementation of Discord application (slash) commands.
- `Interactions.cs`: Handles Discord interaction events.
- `Providers.cs`: Abstraction for data providers (e.g., Notion).
- `NotionRestClient.cs`: REST client for Notion API.
- `Entities/`: Contains data models and Notion-related entities.
- `config.json`: Configuration file (see `config.example.json` for template).

</details>


## Getting Started

<details>

<summary>Getting Started</summary>

### Prerequisites
- [.NET 10.0 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)
- A Discord bot token
- PostgreSQL 17 or Docker Compose
- A GitHub token for authenticated pull-request reads (recommended)
- Existing Notion token and page IDs only while importing the current tracker

### Setup
1. **Clone the repository:**
   ```sh
   git clone https://github.com/Aiko-IT-Systems/AITSYS.Discord.LibraryDevelopmentTracking.git
   cd AITSYS.Discord.LibraryDevelopmentTracking/src
   ```
2. **Configure the bot:**
   - Copy `config.example.json` to `config.json` and fill in the Discord credentials. Do not commit `config.json`.
   - Database connection strings are supplied through environment variables, never `config.json`: set `TRACKER_DATABASE_CONNECTION_STRING` for the main tracker account and `PUBLIC_TRACKER_DATABASE_CONNECTION_STRING` for the restricted `tracker_public` account. Configure a reachable Redis server with `tracker_config.redis_connection_string` or `TRACKER_REDIS_CONNECTION_STRING`. Set `GITHUB_TOKEN` (or `tracker_config.github_token`) to enable authenticated PR polling. The public catalogue is served at `/public/` on the same host and derives links from `discord_config.public_host`. Its database login can read only the published catalogue view. The public client fetches feature summaries and aggregated statistics first, then requests one feature’s library rows when that feature is opened. `discord_config.user_allowlist_only` makes `allowed_user_ids` the only Activity authorization source, excluding app-team and guild allowances; leave it false for the usual whitelist behavior.
   - For Docker Compose, copy `.env.example` to `.env`, replace both database passwords with unique random values, optionally set `GITHUB_TOKEN`, then run `docker compose up -d --build`. The container timezone defaults to UTC. Compose builds both connection strings and supplies them to the app; PostgreSQL is not published to the host and its named volume is `tracker-database`. Keep `.env` private.
   - For direct local runs, export both `TRACKER_DATABASE_CONNECTION_STRING` and `PUBLIC_TRACKER_DATABASE_CONNECTION_STRING` in the process environment. The app does not load `.env` files itself.
   - After first startup, an administrator can use **Admin → Import from Notion** to copy the configured trackers. This action is transactional and refuses to run once any feature exists. Review the imported data before switching production traffic.
   - In **Admin → Test Bot Registry**, select a server and choose **Import bots from server** to fetch its current bot roster and preview missing accounts. Only the reviewed, still-present bots are imported. Existing registrations, including retired and cross-listed bots, are not changed. New entries start without maintainers. Discord bot-join messages from configured servers automatically record **Added by** when an installer is available; **Use installer** is optional when editing or reviewing a registration.
   - Outside design mode, each new verified bot join also gets a no-ping Discord reply in the join channel with **Assign owner**. Server admins can assign a human member; in additional registry servers, installers can also claim their own newly added bots. This only creates or fills an unassigned registry entry and never transfers Discord application ownership, overwrites another owner, or restores a retired entry.
   - Staff enable/disable features and make them public/private in **Admin → Public catalogue**. Private features stay out of `/public/`; public visibility is a boolean and takes effect immediately. Activity and catalogue routes share one host and container, while the public endpoints query through the dedicated read-only role and security-barrier view.
   - The public catalogue never receives the Activity `config.json`. Its database role receives `SELECT` on `public_feature_catalog` only; it cannot read implementation notes, audit history, Discord role IDs, Notion references, or pull-request records. Do not grant this role membership in other database roles.

3. **Build the project:**
   ```sh
   npm ci
   npm run build
   dotnet build
   ```

4. **Run the bot:**
   ```sh
   dotnet run
   ```

### Publishing
For Linux deployment, use Docker Compose or the provided `publish.sh` script:
```sh
cd AITSYS.Discord.LibraryDevelopmentTracking/linux
./publish.sh
```

</details>

## Contributing
At the current stage, contributions are not being accepted. Future plans may include opening the project for community contributions.

## License
This project is licensed under the <b>AGPL-3.0-or-later</b> License. See `LICENSE.md` and `LICENSE_NOTICE.md` for details.

## Acknowledgements
- [DisCatSharp](https://github.com/Aiko-IT-Systems/DisCatSharp) for Discord API integration
- [Notion API](https://developers.notion.com/) for project management features
- [Newtonsoft.Json](https://www.newtonsoft.com/json) for JSON handling
- [Matthias Frank](https://matthiasfrank.de/en/notion-colors/) for Notion color mapping
