# Tracker Docs bundles

The desktop shortcut and host importer default to a sibling named
`discord-api-docs` next to the tracker repository. The published branch is
`cap/feature-stack`. Use a bare repo on the host and a regular checkout on
the desktop. The importer refuses to write to a regular checkout.

## Quick checklist

1. Make sure `cap/feature-stack` contains what you want to show. The exporter reads that branch's latest **commit**, even if another branch is checked out. A merge or fast-forward counts as an update; an unsaved or uncommitted edit does not.
2. Open PowerShell 7 in the folder where you want the file and run `Export-TrackerDocsBundle`. It prints the branch, tip, starting point, and commits it will include. It writes one `tracker-docs-<sha>.bundle` and never pushes anything.
3. In the Activity, go to **Administration → Docs Bundles → Upload bundle** and choose the file. Check that the bundle history shows the new commit as **Current**. A rejected upload leaves the previous docs live.
4. Tracker links don't change on upload. If a tracker needs a new docs commit, use **Assign to tracker** or paste the commit SHA straight into its **Gremlin documentation commit** field. Save the tracker to apply the link.

### If you just merged upstream

Try the normal export above first. No separate docs commit is needed. If upload fails because the server is missing the starting commit, use the SHA of the last successful upload as the starting point instead. From the tracker checkout on the host, read that SHA with:

```sh
git -C ../discord-api-docs rev-parse refs/heads/cap/feature-stack
```

Then on Windows, substitute the full SHA you got:

```powershell
Export-TrackerDocsBundle -PublishedTip <full-sha>
```

If that SHA is still in your branch history, this includes everything the server is missing, even upstream commits from the merge. Upload the new file normally. If the branch was rebased and the old tip is no longer an ancestor, the command warns you and falls back to the shared upstream base. If the server is missing that base too, fetch upstream in the bare repo first, then retry the upload. Don't force-update the published branch by hand.

### What a bundle includes

By default, it includes the commits on `cap/feature-stack` after the last commit it shares with the local `upstream/main` ref. The receiving repo must already have that shared commit. Use `-Upstream` for a different shared base, `-Branch HEAD` for the checked-out branch, and `-OutputDirectory` for a different output folder.

## Import on the host

After seeding the bare repo with the shared upstream history, run these
commands from the tracker's `src` directory with its Node dependencies installed:

```sh
node scripts/import-tracker-docs.mjs /path/to/tracker-docs.bundle
```

Use `--repo /path/to/discord-api-docs` before the bundle path to override the
sibling location. If the branch is already pushed, fetch it into a separate
staging ref and pass that ref to the same importer:

```sh
git -C ../../discord-api-docs fetch origin refs/heads/cap/feature-stack:refs/tracker-docs/staging/github
node scripts/import-tracker-docs.mjs --ref refs/tracker-docs/staging/github
```

The importer renders all allow-listed pages before updating the published
ref. Rewrites archive the old tip for history and review. No tracker link is
remapped automatically.

## Activity and Admin

The optional `docker-compose.docs.yml` overlay connects the Activity to a
private Docs service. Set a random `TRACKER_DOCS_SECRET` (at least 24
characters) for both containers. Set `TRACKER_DOCS_REPO_PATH` to an
existing, seeded bare repo if it is not the default sibling path. Give
the service's non-root Node user (UID 1000 in the image) write access to
that dedicated repo. Do not mount the development checkout there.

The Docs service alone writes Git refs. The Activity serves Docs through
its existing private-tracker access check, and only tracker managers may
upload in Admin → Docs Bundles. Uploads are limited to 16 MiB and are not
saved as files after import. A successful import records its tip in the
bundle history; it never changes tracker links. **Assign to tracker** saves
the link directly, with the usual revision check.

Reader Docs uses the newest enabled tracker’s linked commit on the imported
branch, not the bundle tip. The selected tracker only controls Diff and
highlights. If an enabled commit includes a disabled tracker’s linked commit
in its ancestry, it is skipped and flagged under **Tracker links to review**.
If a disabled tracker points to a commit archived after a rewrite, relink it
to its new SHA before the reader view can resume. Trackers from before the
docs rework are skipped. Link unreleased changes to their disabled trackers
before enabling a later commit: unlinked changes do not create a cutoff.
When there is no eligible revision, Docs does not fall back to the bundle tip.

For local Vite-only reading, set `TRACKER_DOCS_PREVIEW_REPO` before startup.
