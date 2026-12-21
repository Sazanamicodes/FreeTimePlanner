"""Prepare an already published Blazor site for GitHub Pages; no secrets or data import."""
import argparse
import hashlib
import os
import json
import re
import shutil
from pathlib import Path


def prepare(site: Path, base_path: str) -> None:
    if not re.fullmatch(r"/(?:[A-Za-z0-9_.-]+/)*", base_path):
        raise ValueError("Base path must start/end with / and contain only repository path segments.")
    index = site / "index.html"
    html = index.read_text(encoding="utf-8-sig")
    html, count = re.subn(r'<base\s+href="[^"]*"\s*/?>', f'<base href="{base_path}" />', html, count=1)
    if count != 1:
        raise ValueError("Published index.html must have a base element.")
    for name in ("appsettings.json", "_framework/blazor.webassembly.js", "startup.js"):
        if not (site / name).is_file():
            raise ValueError(f"Missing published asset: {name}")
    config = json.loads((site / "appsettings.json").read_text(encoding="utf-8-sig"))
    if not config.get("Supabase", {}).get("PublishableKey", "").startswith("sb_publishable_"):
        raise ValueError("Only a Supabase browser publishable key may be deployed.")
    if not config["Supabase"]["Url"].startswith("https://"):
        raise ValueError("Supabase must use HTTPS.")
    # Fail closed if any database or credential store enters the static website.
    forbidden = {".db", ".sqlite", ".sqlite3", ".pfx", ".p12", ".key", ".pem"}
    for file in site.rglob("*"):
        if file.is_file() and (file.suffix.lower() in forbidden or file.name == ".env"):
            raise ValueError(f"Private file cannot be published: {file.name}")
    # dotnet.js embeds the resource manifest. Version its URL on every deployment,
    # otherwise a cached manifest can request assemblies removed by a later release.
    version = os.environ.get("GITHUB_SHA", "")
    if not re.fullmatch(r"[a-f0-9]{7,64}", version):
        version = hashlib.sha256((site / "_framework/dotnet.js").read_bytes()).hexdigest()[:16]
    html = re.sub(r'\s*<meta name="planner-build" content="[^"]*"\s*/?>', "", html)
    html = html.replace("</head>", f'<meta name="planner-build" content="{version}" />\n</head>')
    html = re.sub(r'src="(_framework/blazor\.webassembly\.js|startup\.js)(?:\?[^"]*)?"',
                  lambda match: f'src="{match.group(1)}?v={version}"', html)
    index.write_text(html, encoding="utf-8")
    for extension in (".br", ".gz"):
        index.with_name(index.name + extension).unlink(missing_ok=True)
    shutil.copyfile(index, site / "404.html")
    (site / ".nojekyll").touch()
    print(f"Prepared GitHub Pages artifact at {site} with base path {base_path}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("site", type=Path)
    parser.add_argument("--base-path", required=True)
    args = parser.parse_args()
    prepare(args.site, args.base_path)
