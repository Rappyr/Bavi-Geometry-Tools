"""MkDocs hooks for the documentation website (mkdocs.yml: hooks).

The pages are written once, for three readers: the website, GitHub's own Markdown view, and the copy installed with
the package. Two things in them need help on the website only:

| In the page | On the website |
|---|---|
| `▶ **Video:** [What it shows](videos/clip.mp4)` on its own line | A video player for that file, with the text as its caption. GitHub's Markdown view never plays a repository's video (it strips `<video>`), so there it stays a link to the file. |
| `<details>` with Markdown inside (tables, lists) | `<details markdown="1">`, so the Markdown inside is rendered (md_in_html) instead of shown as text. |
"""
import html
import re

VIDEO_LINE = re.compile(r"^▶\s*\*\*Video:\*\*\s*\[([^\]]*)\]\((videos/[^)\s]+\.(?:mp4|webm|mov))\)\s*$", re.I | re.M)
DETAILS = re.compile(r"<details(?![^>]*\bmarkdown=)([^>]*)>", re.I)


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


def on_page_markdown(markdown, page, config, files, **kwargs):
    markdown = VIDEO_LINE.sub(_player, markdown)
    markdown = DETAILS.sub(lambda m: f'<details markdown="1"{m.group(1)}>', markdown)
    return markdown
