# Repository settings checklist

Settings only the maintainer can change, on [github.com/Neverdecel/brakecue](https://github.com/Neverdecel/brakecue). GitHub moves its menus now and then, so a name may differ slightly. "Now" is how things stood on 2026-12-25.

## Private vulnerability reporting

Now: **off**. `SECURITY.md` depends on it, so do this one first.

1. **Settings** → under *Security*, **Advanced Security** (called *Code security* before).
2. Next to **Private vulnerability reporting**, choose **Enable**.
3. Check: the **Security** tab → **Advisories** shows **Report a vulnerability** to someone who is logged in to another account.

## Discussions

Now: **off**.

1. **Settings** → **General** → scroll to **Features**.
2. Tick **Discussions**.
3. Choose **Set up discussions**, edit the welcome post, and choose **Start discussion**. This post is public.
4. Suggested categories: *Announcements*, *Q&A*, *Ideas*, and *Show and tell* for rigs and settings.

If questions should go to Discussions from then on, add a link to it in `.github/ISSUE_TEMPLATE/config.yml` and remove `question.yml`.

## Homepage

Now: **empty**. Leave it empty: BrakeCue has no website, and a link to one that does not exist only confuses people. If you do want something there, the repository's own address is the only honest choice, and it adds nothing.

To change it once there is a site: the repository's main page → the gear next to **About** → **Website** → **Save changes**.

## Social preview

The image is ready: [`docs/images/social-preview.png`](images/social-preview.png), 1280x640 and under 1 MB.

1. **Settings** → **General** → **Social preview** → **Edit** → **Upload an image**, and choose that file.
2. Check: the image shows under **Social preview** on the same page.

## Labels

GitHub's default labels are in place, and the issue forms use three of them: `bug`, `enhancement` and `question`. Add these under **Issues** → **Labels** → **New label**:

| Label | Color | Description |
|---|---|---|
| `cue-feel` | `#D93F0B` | How or when a signal plays |
| `installer` | `#5319E7` | Install, repair or uninstall |
| `hardware` | `#1D76DB` | Pedals, shakers and their setup |
| `needs-recording` | `#FBCA04` | Waiting for a session recording |
| `needs-testing` | `#C2E0C6` | Needs a sim, car or pedal the maintainer does not have |
| `sim: iracing` | `#BFD4F2` | iRacing |
| `sim: raceroom` | `#BFD4F2` | RaceRoom |
| `sim: forza` | `#BFD4F2` | Forza Motorsport (2023) |
| `sim: ac-evo` | `#BFD4F2` | Assetto Corsa EVO |
| `new-sim` | `#0E8A16` | A request for a sim that is not supported |

## Templates

There is nothing to switch on. GitHub picks up the issue forms, the pull request template and `SECURITY.md` by itself once they are on the default branch, `main`. After pushing, check:

- [ ] [New issue](https://github.com/Neverdecel/brakecue/issues/new/choose) offers *Bug report*, *Feature request*, *Question* and a blank issue
- [ ] A new pull request starts with the template
- [ ] The **Security** tab shows the policy
