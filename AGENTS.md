# Architecture

Pinna2HRTF is a headless application with two native clients. A user with the installed CLI and its documented runtime dependencies must be able to perform every project operation from a terminal. Verify resource and executable discovery from a working directory outside the checkout.

- Implement project operations once in HRTFCalculation and expose them through the public Pinna2HRTF command. Introduce or extend the CLI operation before wiring either UI to it. Route interactive and machine clients to the same implementation.
- Python owns project formats, defaults, validation, path relocation, stage dependencies, output ownership, freshness, and all changes to project files and scientific artifacts. Put locks, stale-input checks, safe publication, rollback, and cancellation at the operation that owns the write.
- Swift and C# own windows, dialogs, rendering, selection, unsaved form values, and app-local preferences. Send an edit or run request to the CLI and render its result. A camera rotation is presentation. Applying a transform to a saved mesh is a backend operation.
- Use one native CLI client per platform for launching the packaged runtime, sending requests, receiving results, and surfacing errors. Keep platform-specific process and rendering details local. Keep Python snippets, private-module invocations, and project-format serializers out of UI code.
- Document commands and machine-readable payloads alongside the CLI usage. Keep stdout parseable in machine mode, route diagnostics to stderr, and expose failures through stable error information and a nonzero exit status for failed commands. Preserve existing scripts and saved projects when evolving the interface.

# Documentation

Never add anything to `README.md`. Put agent and contributor guidance in `AGENTS.md`, and document commands, payloads and user-facing behaviour in the website documentation under `website/docs`.

# Writing

These rules apply to all text people read: the website, documentation, app text, `ProjectSettingHelp.json`, CLI help, log and error messages, release notes, commit messages and this file. Before writing, read the text around the change and match it. When editing, keep the meaning and every fact.

## Voice

- Write for a researcher who knows acoustics but not this code. Explain an abbreviation or a special term where a page first uses it, as in "the evaluation grid (the source directions)".
- In the documentation, address the reader as "you", give steps as commands and use contractions: "Leave the cut open. The app closes the canal later." Start with what the reader needs or does. Put background after it.
- Setting help, CLI help and error messages use no contractions. Setting help says what the setting does, then its unit, limits and default: "Highest simulated frequency, in Hz."
- An error message says what is wrong and, when the user can fix it, what to do: "Acoustic torso grid settings changed. Run Simulation setup again." Do not apologize, blame the user or write "please".
- State limits and side effects plainly: "The installer isn't signed, so Windows may show a warning."
- A commit subject is an imperative sentence without a final period that names the change: "Limit Mac update checks to 20 seconds and show their progress".

## Names and spelling

- Use one name per thing and repeat it. The steps that process data are Preparation, Parametric ear model, Simulation setup, Calculation and SOFA export. Users see "step". `stage`, `preprocessing` and other internal ids appear only as code or in the JSON documentation.
- Left and right always mean the left and right of the scanned person.
- Quote a button, menu or setting exactly as the app shows it, including capitals and the ellipsis.
- The documentation uses British spelling with "-ize": "centre", "colour", "licence", "modelling", "normalize". The apps and `ProjectSettingHelp.json` use "center" and "color", but "modelling" and "millimetres". Follow the text you are editing, and never respell code, keys or file names.
- Give numbers with their unit and a space: "187.5 Hz", "0.75 mm". Write "22,000", not "22000", in prose.

## Sentences

- Put one idea in a sentence and split any sentence the reader has to reread. Write whole sentences with their articles and verbs, except in labels, table cells and short help text. Spell out arrows and abbreviations such as "e.g.".
- Use the active voice and name the actor, unless it is unknown or does not matter.
- Use the plain word: "use", not "utilize" or "leverage", and "to", not "in order to". Say "is" or "has", not "serves as", "boasts" or "features".
- Say what something does and give the mechanism or the number: "Without it you get about 335,000 faces instead of 22,000", not "greatly improves performance". Cut any sentence that could appear unchanged in another project's documentation.
- Cut filler such as "it is important to note that", and cut adverbs that add nothing. Hedge once at most, with "may".
- Name the source of a claim or delete the claim. Cite papers as "Palm et al., 2021".
- Write literally. Avoid metaphors, aphorisms and code that "talks", "refuses" or "wants". Avoid abstract nouns such as "landscape", "paradigm", "scaffolding", "harness" and "north star". Words like "surface", "vector" and "primitive" are fine in their geometric or technical sense.
- Avoid "additionally", "crucial", "delve", "enhance", "foster", "pivotal", "showcase", "testament", "underscore" and "vibrant".
- Do not end a sentence with an "-ing" phrase that adds no fact, such as "ensuring reliable results".
- Do not write "not just X, but Y". Do not stretch a list to three items. Use "from X to Y" only for a real range.
- Leave out greetings, praise, offers of help and closing summaries. End on the last fact.

## Punctuation and formatting

- Do not use em dashes, en dashes or hyphens as sentence dashes, or parentheses in their place. Use a period or a comma. Hyphens in compound words, en dashes in number ranges and names such as "energy–time curve", and parentheses around units, examples and definitions are fine.
- Use a colon before a list, an example or a value, not to join two clauses. Do not join clauses with a semicolon either.
- Use straight quotes and apostrophes. Use no decorative emojis.
- Write headings in sentence case. Mac buttons, menu items and window titles follow the title case rule under Mac interface design.
- Use bold sparingly, not for every name or abbreviation. Do not start an item with a bold label that the rest of the item repeats.

# Code style

- Make the smallest complete change that solves the underlying problem. Reuse existing code where possible. Avoid unrelated refactoring, formatting changes and new abstractions. If a broader change is necessary, explain why.
- Use descriptive domain names, explicit units where relevant, and straightforward control flow. Remove dead branches, commented-out implementations, pass-through wrappers, and repeated conversions after checking their callers.
- Write first-party implementation code without explanatory comments. Express intent through names and structure. Move durable scientific rationale, coordinate conventions, and format rules into the relevant documentation before deleting the original explanation. Preserve required license notices, shebangs, compiler and tool directives, and user-visible CLI help. Leave vendored and generated sources to their upstream owners.
- Before adding a function, find the existing operation and inspect its callers. Consolidate equivalent behavior at its owner. Compare units, coordinate frames, platform path semantics, side effects, and failure behavior before merging similar functions. Extract an abstraction only when it removes real duplication or isolates a concrete dependency.
- Migrate one complete operation at a time. Exercise it from the installed CLI and through both UI entry points on copies of representative projects. Check legacy inputs, expected outputs, and relevant failure or cancellation paths before deleting superseded code.

# Versions

Change the version in every place that carries it: `pyproject.toml` and `uv.lock`, `HRTFCalculation/__init__.py` (recorded in new projects as `project.created_with_version`), `Scripts/build_release_app.sh`, `MARKETING_VERSION` in the Xcode project, the Windows `.csproj` and window title, and the fallback in `AboutWindow.swift`.

# Releases and update checks

GitHub releases are the only distribution and update channel. Do not add anything that needs paid hosting.

- The update channels are `stable`, `beta` and `alpha`. The backend and the Mac app still accept `main`, the name `stable` had in 2.0.1-alpha1.
- Tag stable releases `v2.0.2`, betas `v2.1.0-beta1` and alphas `v2.1.0-alpha1`. Mark betas and alphas as pre-releases on GitHub.
- For a beta or alpha, put the full version including its ending, such as `2.1.0-beta1`, in `HRTFCalculation/__init__.py`, `APP_DISPLAY_VERSION` and `APP_ARTIFACT_VERSION` in `Scripts/build_release_app.sh`, and `InformationalVersion` in the Windows `.csproj`. Keep `APP_VERSION`, `MARKETING_VERSION`, `AssemblyVersion` and `FileVersion` numeric. The apps compare the full version, so without its ending a beta never gets offered the final version.
- Attach a `.dmg` with `macOS` in its name and an `.exe` with `Windows` in its name, each with its `.sha256`. The apps only offer a release that has an installer for their platform.
- Build releases with the `Build release` workflow (`.github/workflows/build-release.yml`). It builds both installers from the chosen branch and puts them in a draft release. It stops when the version differs between the places that carry it or is already published. Test the installers before publishing the draft.
- The Mac app supports macOS 14. `Scripts/build_release_app.sh` stops when a bundled program needs a newer macOS. The libraries inside pymeshlab are exempt: they are marked for macOS 15 but used no newer system functions when checked in version 2025.7.post1. Check them again when updating pymeshlab.
- Update the website download links once the release is published, not before.
- `HRTFCalculation/Updates.py` owns version order, channels and installer matching for both apps. Swift and C# only fetch the release list, keep the user's choices, show the result and install the update it names.
- The apps check at most once a day, never interrupt running work or an open editor, and stay silent when an automatic check fails. Nothing is downloaded or installed until the user chooses it. Keep Skip This Version and the option to turn automatic checks off. On a Mac, an automatic check only adds the Update Available toolbar button; alerts are for checks the user starts.
- The Mac app installs updates itself. It accepts only installers from this repository's releases whose size and GitHub SHA-256 digest match, and only an intact app with the same bundle identifier and, once releases are signed, the same signing team. Keep these checks. When the app can't replace itself or a release has no digest, it opens the release page.
- The Windows app downloads the installer itself, accepts it only when its size and GitHub SHA-256 digest match, and runs it silently after the app has quit. Keep the installer an Inno Setup installer that accepts `/SILENT` and `/DIR`, and never change the `AppId` in `Scripts/windows/Pinna2HRTF.iss`: Windows would then keep the old version next to the new one. A copy without Inno Setup's uninstaller next to it, or a release without a digest, opens the release page.
- The Mac app swaps the versions while it quits and then registers the new one with Launch Services. Without that, macOS refuses to open an ad-hoc signed replacement. Test updates from `/Applications`.

# Website and documentation versions

- `Scripts/build_website.py` builds the published site: the home page from `main`, plus the documentation of `main` and of every stable release tag from `v2.0.0` on. Betas and alphas are not shown. `/docs/` opens the latest stable release.
- Publishing a GitHub release rebuilds the site. A push to `main` that touches the website does too.
- Edit only the pages under `website/docs`. Released versions come from their tags, so a later correction appears under `main` and in the next release.
- Preview with `python3 Scripts/build_website.py <new folder>` and serve that folder.

# Mac interface design

- Follow Apple's Human Interface Guidelines (https://developer.apple.com/design/human-interface-guidelines) strictly for every Mac window, sheet, menu, toolbar, sidebar, inspector, control and settings pane. Prefer standard SwiftUI and AppKit components over custom drawing, and keep every toolbar command available in the menu bar with standard keyboard shortcuts.
- Adopt Liquid Glass as the HIG describes it. Use it only for the functional layer that floats above content: toolbars, sidebars, inspectors, popovers and floating controls. Never put glass in the content layer or stack glass on glass. Let standard components pick up glass automatically, use `glassEffect`, `GlassEffectContainer` and the glass button styles only for custom floating controls, and avoid custom backgrounds or tints on bars. Respect Reduce Transparency, Increase Contrast and the user's glass preference.
- Keep interface text short, plain and specific, written the way Apple writes its own apps. Use labels, titles and standard control names rather than explanatory sentences. Do not add helper paragraphs, captions or status prose under controls; put rarely needed explanations in help tags (`.help`) or the documentation. Avoid AI-sounding wording such as filler, hedging, marketing tone, and phrases like "seamlessly", "effortlessly", or "Let's". Use title case for menu items, buttons and window titles, sentence case for labels, and end with an ellipsis only when the command asks for more input before it acts.
- Verify UI changes in the running app with screenshots in light and dark appearance before reporting them done.

# Verification

`Scripts/verify/fast.py` checks project operations and whole-head Simulation setup without running NumCalc. Run it for every change to the backend. `Scripts/verify/pipeline.py` runs a coarse simulation of both test ears through SOFA export in one to two minutes. `website/docs/building.html` describes both.

GitHub runs `fast.py --without-simulation-setup` once, on Linux, for pushes to `main` and pull requests that change the backend, its dependencies or the checks (`.github/workflows/checks.yml`). Only `Build release` checks on Mac and Windows. It runs both scripts against the finished apps and creates no draft if one fails. The `checks` dependency group in `pyproject.toml` holds the packages the scripts and the project operations need, so a push needs neither Blender nor PyTorch.

Verify the real artifact: run the operation, read the files it wrote and look at the screen. A successful build, an exit code or a dry run alone is not proof. If a check could not run, say so.

- Automated checks are allowed when they run the public `Pinna2HRTF` command on copies of real inputs and check what a user could observe: replies, exit status, written files and scientific values. Do not mock Mesh2HRTF, NumCalc or the stages, and do not test private functions, call order or view code.
- Take expected values from the documentation, physics or an independent reference, not from the code under test. Before keeping a check, break the behaviour once and confirm that the check fails.
- Run checks from a folder outside the checkout, on a copied project whose path contains a space, with a separate `HOME`. Never run them on a user's project.
- When a bug is fixed, add a check if it can be reproduced through the command. Otherwise record the manual steps that reproduce it.
- Changes to the solver, meshing, export or dependencies need `pipeline.py`. Changes that both apps depend on need a check in both; name the platform you could not check.
- Never update a numerical baseline just to make a check pass. State which scientific change explains the new values.

# Personal instructions

If `AGENTS.local.md` exists, follow it as well. It holds one person's own workflow, is ignored by Git and must not be committed. Keep rules that apply to every contributor in this file.
