## What and why

<!-- What changes, and for which problem? Link the issue. Anything that changes how the cue feels needs an issue first. -->

## Checks

- [ ] Core tests pass: `dotnet test tests/BrakeCue.Core.Tests`
- [ ] Engine changes have a test
- [ ] Docs and `CHANGELOG.md` are updated where users notice the change
- [ ] No personal data in recordings, logs or screenshots

## Plugin or installer changes

CI cannot build these, because SimHub's assemblies are not redistributable. Write "not applicable" if you only touched the core or the docs.

- [ ] Built locally on Windows with SimHub installed
- Sim, car and track I tried it in:
- Pedals or shaker:

## Changed thresholds or defaults

Replay the same recording before and after, and paste both outputs. Write "not applicable" if no threshold or default changed.

```
dotnet run --project tools/BrakeCue.Replay -- "<recording folder>"
```

<details><summary>Before</summary>

```

```

</details>

<details><summary>After</summary>

```

```

</details>
