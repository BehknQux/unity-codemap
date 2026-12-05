# Unity Code Map

![Code map](docs/screenshot.jpg)

A GitHub Action that reads a Unity project's C# scripts, draws an interactive code map, and publishes it to GitHub Pages. No Unity installation required.

## What's in the map

- **Class boxes** grouped by folder, with arrows for *inherits*, *creates*, *calls*, and *uses*
- **Method details** for each class, showing what it calls and what calls it
- **Health** tab: undocumented items, long methods, too many parameters, unused code, and high-dependency classes
- **Tours** tab: step-by-step call walkthroughs starting from annotated methods
- **New** tab: classes and methods added in the latest change
- **Branch picker**: a separate map per branch
- **Source links**: jump directly to the exact line on GitHub

## Quick start

1. Add `.github/workflows/codemap.yml` to your repository:

```yaml
name: Code map
on:
  push:
    branches: [main]
  workflow_dispatch:
permissions:
  contents: read
  pages: write
  id-token: write
concurrency:
  group: pages
  cancel-in-progress: true
jobs:
  map:
    runs-on: ubuntu-latest
    environment:
      name: github-pages
      url: ${{ steps.map.outputs.page_url }}
    steps:
      - uses: actions/checkout@v4
        with:
          fetch-depth: 0
      - id: map
        uses: BehknQux/unity-codemap@v1
```

> `fetch-depth: 0` is required so the action can read git history for the **New** tab and per-branch maps.

2. Go to **Settings → Pages** and set **Source** to **GitHub Actions**.
3. Push to `main`. Your map will be live at `https://<owner>.github.io/<repo>/`.

## Inputs

| Input | Description | Default |
| --- | --- | --- |
| `source` | Folder with the C# scripts, relative to the repository root | `Assets/Scripts` |
| `config` | Optional settings file (title, folder groups), relative to the repository root | `.codemap.json` |
| `all-branches` | Draw one map per branch (with a branch picker) instead of only the current branch | `"true"` |
| `deploy` | Publish to GitHub Pages. Set to `"false"` to only build the site into `_site` | `"true"` |

## Configuration

Create an optional `.codemap.json` in your repository root:

```json
{
  "title": "My Game code map",
  "groups": [
    { "folder": "Game/AI", "label": "Enemy AI", "icon": "brain", "color": "#ff4fa3" },
    { "folder": "UI", "label": "Menus", "icon": "layout" }
  ]
}
```

- `folder`: path relative to `source`
- `icon`: icon name from [phosphoricons.com](https://phosphoricons.com)
- `color`: optional hex color

If omitted, top-level folders are grouped and colored automatically.

## Flow annotations (Tours)

Add `<flow>Title</flow>` to a method's XML doc comment to include it in the **Tours** tab. Inside the method, use comments to define steps:

```csharp
/// <summary>Handles player damage.</summary>
/// <flow>Take Damage</flow>
public void TakeDamage(int amount)
{
    // flow: Reduce health | Clamps at zero
    health = Mathf.Max(0, health - amount);

    // flow ask: Is player dead?
    if (health == 0)
    {
        Die();
    }

    // flow loop: Notify listeners
    foreach (var listener in listeners)
    {
        listener.OnDamaged(amount);
    }
}
```

- `// flow: step name | optional note` — regular step
- `// flow ask: question` — placed above an `if` statement
- `// flow loop: loop name` — placed above a loop

## Privacy warning

GitHub Pages sites are **public** on GitHub Free plans. If you use this action on a private repository, your project's code structure will be publicly visible.

## License

[MIT](LICENSE)
