# Moving from FullBody Studio

KineForge Studio is the new name of FullBody Studio. The first time KineForge starts, it imports
your FullBody Studio data automatically. You do not need to do anything.

## What is imported

From `%LOCALAPPDATA%\FullBodyStudio`:

- the database (`fullbodystudio.db`): profiles, calibration history, device names;
- `settings.json`, `discord.json`, `active-profile.json`;
- the `recordings`, `plugins` and `backups` folders.

Profiles are upgraded to the current profile format. Old recordings (`.fbsrec`) play in Motion
Studio as they are. Backups made with FullBody Studio can be restored with **Settings → Restore**.

## How it is done safely

1. A zip of the FullBody Studio folder is written to
   `%LOCALAPPDATA%\KineForge\backups\fullbodystudio-before-migration-<date>.zip`.
2. The database is copied to a staging folder and checked for integrity. Each profile is loaded
   and validated; settings files must be valid JSON.
3. Only then are the files moved into place. The database goes last, so an interrupted import
   is simply retried on the next start.

**The FullBody Studio folder is only read.** Nothing in it is changed or deleted. After you have
checked that everything is there, you may delete it yourself.

A message after the start tells you how many profiles, calibration records and recordings were
imported. The full result is in `%LOCALAPPDATA%\KineForge\migration.json`.

## When the import does not run

- KineForge already has data (`kineforge.db` exists). The import never overwrites KineForge data.
- The data folder was changed with `KINEFORGE_DATA_DIR`. Test setups never pull in your real data.
- Portable mode: copy FullBody Studio's files into the `data` folder yourself, then start
  KineForge; it imports a `fullbodystudio.db` it finds there.

If the import fails, the message says why and the FullBody Studio data stays untouched. You can
remove `%LOCALAPPDATA%\KineForge` and start KineForge again to retry.

## Other renamed things

| FullBody Studio | KineForge |
|---|---|
| `FBS_DATA_DIR` | `KINEFORGE_DATA_DIR` (the old name still works) |
| `.fbsrec` recordings | `.kfrec` (old files still play) |
| `/fbs/joint/...` network input | `/kineforge/joint/...` (old addresses still work) |
| SteamVR driver `fullbodystudio` | `kineforge`. Unregister the old driver in FullBody Studio, or uninstall it, so SteamVR does not load both. |
