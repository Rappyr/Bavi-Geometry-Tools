"""MkDocs hooks for the documentation website (mkdocs.yml: hooks).

The pages are written for two readers: the website and GitHub's own Markdown view of the repository. The package
download carries no documentation (the owner, 2026-11-28: the tool's Documentation... buttons open the website).
Two things in the pages need help on the website only:

| In the page | On the website |
|---|---|
| `▶ **Video:** [What it shows](videos/clip.mp4)` on its own line | A video player for that file, with the text as its caption. GitHub's Markdown view never plays a repository's video (it strips `<video>`), so there it stays a link to the file. |
| `<details>` with Markdown inside (tables, lists) | `<details markdown="1">`, so the Markdown inside is rendered (md_in_html) instead of shown as text. |

The build also stops when a file in images/ or videos/ is used by no page (2026-11-28: eleven leftover pictures were
published and shipped). The social card, images/bavi-geometry-tools.png, counts as used by overrides/main.html.
"""
import html
import os
import re

from mkdocs.exceptions import PluginError

VIDEO_LINE = re.compile(r"^▶\s*\*\*Video:\*\*\s*\[([^\]]*)\]\((videos/[^)\s]+\.(?:mp4|webm|mov))\)\s*$", re.I | re.M)
DETAILS = re.compile(r"<details(?![^>]*\bmarkdown=)([^>]*)>", re.I)
MEDIA_REF = re.compile(r"(?:images|videos)/[A-Za-z0-9._\-]+")
MEDIA_FOLDERS = ("images", "videos")
OVERRIDES = os.path.join(os.path.dirname(os.path.abspath(__file__)), "overrides")

_used = set()


def _player(match):
    caption, src = match.group(1).strip(), match.group(2)
    lines = [
        '<figure class="bavi-video" style="margin:1em 0">',
        f'<video controls preload="metadata" src="{html.escape(src, quote=True)}" style="width:100%;max-width:960px"></video>',
    ]
    if caption:
        lines.append(f"<figcaption>{html.escape(caption)}</figcaption>")
    lines.append("</figure>")
    return "\n" + "\n".join(lines) + "\n"


def on_pre_build(config, **kwargs):
    _used.clear()
    for root, _, names in os.walk(OVERRIDES):
        for name in names:
            with open(os.path.join(root, name), encoding="utf-8") as f:
                _used.update(MEDIA_REF.findall(f.read()))


def on_page_markdown(markdown, page, config, files, **kwargs):
    _used.update(MEDIA_REF.findall(markdown))
    markdown = VIDEO_LINE.sub(_player, markdown)
    markdown = DETAILS.sub(lambda m: f'<details markdown="1"{m.group(1)}>', markdown)
    return markdown


def on_post_build(config, **kwargs):
    unused = []
    for folder in MEDIA_FOLDERS:
        path = os.path.join(config["docs_dir"], folder)
        if not os.path.isdir(path):
            continue
        for name in sorted(os.listdir(path)):
            if os.path.isfile(os.path.join(path, name)) and f"{folder}/{name}" not in _used:
                unused.append(f"{folder}/{name}")
    if unused:
        raise PluginError("Media no page uses (link it from a page, or delete it): " + ", ".join(unused))
