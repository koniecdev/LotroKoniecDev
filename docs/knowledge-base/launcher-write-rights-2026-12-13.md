# What write rights stop the launcher's admin prompt (2026-12-13)

**Question (#1707):** the game sits in Program Files. After which write rights does the real
`LotroLauncher.exe` stop asking for administrator rights, and do those rights survive a game update and a
deleted text file?

**Answer:** only rights on the **whole game folder** stop the prompt. Rights on `client_local_English.dat`
alone are enough for our patch, and a game update keeps them, but the launcher still asks at every start,
and a text file that the launcher makes again has no rights.

## Setup

- Windows 11 (build 26300), an administrator account with UAC on. The launcher was started without admin
  rights each time, and the integrity level of its process was read.
- A full copy of the game (50.3) in `C:\Program Files (x86)\`, with owner and rights reset, so it looked like
  a real install: owner Administrators, `Users` may only read.
- Rights given with Windows' `icacls`, to the built-in Users group (`S-1-5-32-545`).

## Results

| Rights for Users | The launcher, started without admin rights | Our patch without admin rights | The text file deleted, the launcher makes it again |
|---|---|---|---|
| None | Starts itself again as administrator after about 3 s | Refused | – |
| `client_local_English.dat` only: `/grant *S-1-5-32-545:M` | The same, at every start | Works: 23,202 rows applied | The new file has only the folder's read right |
| The folder: `/grant *S-1-5-32-545:(OI)(CI)M` | Stays without admin rights | Works | The new file has the folder's right; nothing asks again |

More findings from the same day:

- **A game update keeps the right on the file.** The launcher changed an older text file in place (3
  iterations, the same file id), and the entry on the file stayed.
- **The launcher makes a deleted text file again by itself** at its next start: the whole 1.99 GB file, in
  under 15 s on the test line. It is clean English. It worked in all three tries on 2026-12-13. A few hours
  later it did not: in five starts the launcher downloaded 100 % of the file and then never wrote it, once
  also when it ran as administrator. So the cause was not the rights, and it looks like SSG's server. A
  player who deletes the file may have to try again later.
- **Our DAT library needs no write right on the folder,** only on the file.
- **Why one file is not enough.** At every start the launcher writes into all 31 data files of the game
  ([BASELINE.md](update-50/BASELINE.md), "The sandbox install"), and it asks for admin rights when it cannot
  open one of them for writing.
- **The grant and links.** `icacls` with an inherited entry does not follow a junction or a symbolic link
  inside the folder. A hard link is another name of the same file, so the file outside the folder gets the
  right too.
- **After rights on the file only,** a program without admin rights can change or delete that file, but it
  cannot put another file or link under its name: Windows refuses to create anything in the folder.
- **VirtualStore lies in such a test.** The `RunAsInvoker` compatibility switch on our 32-bit app makes
  writes into Program Files seem to work, while they land in the player's profile. Build the exe with the
  manifest to test instead.

One game version, one PC. The app builds on these results: spec 0016, "Admin rights for a protected game
folder", and the 2026-12-13 amendment of ADR-0069.
