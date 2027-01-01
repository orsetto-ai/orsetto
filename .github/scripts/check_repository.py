"""Check public repository files from the root of an Orsetto checkout."""

import posixpath
import subprocess
from html.parser import HTMLParser
from pathlib import Path, PurePosixPath
from urllib.parse import unquote, urlsplit
from xml.etree import ElementTree

import yaml
from markdown_it import MarkdownIt
from markdown_it.tree import SyntaxTreeNode
from PIL import Image


def require(condition, path, message):
    if not condition:
        raise SystemExit(f"{path}: {message}")


tracked = subprocess.check_output(
    ["git", "ls-files", "-z", "--", ".", ":(exclude)docs"]
).decode("utf-8").split("\0")
files = {p for p in tracked if p and Path(p).is_file() and not Path(p).is_symlink()}
targets = files | {str(d) for p in files for d in PurePosixPath(p).parents}


def read(path):
    require(path in files, path, "missing or not tracked")
    text = Path(path).read_text(encoding="utf-8").strip()
    require(text, path, "empty file")
    return text


class HtmlLinks(HTMLParser):
    def __init__(self):
        super().__init__()
        self.links = []

    def handle_starttag(self, tag, attrs):
        for key, value in attrs:
            if key in ("href", "src"):
                self.links.append(value)


def check_links(path, text):
    html = HtmlLinks()
    for node in SyntaxTreeNode(MarkdownIt().parse(text)).walk():
        if node.type in ("html_block", "html_inline"):
            html.feed(node.content)
        elif node.type == "link":
            html.links.append(node.attrs["href"])
        elif node.type == "image":
            html.links.append(node.attrs["src"])
    html.close()
    for link in html.links:
        require(link, path, "empty link or image target")
        url = urlsplit(link)
        if url.scheme or url.netloc or not url.path:
            continue
        base = "" if url.path.startswith("/") else posixpath.dirname(path)
        target = posixpath.normpath(posixpath.join(base, unquote(url.path).lstrip("/")))
        require(target in targets, path, f"missing local target: {link}")


def check_form(path):
    form = yaml.safe_load(read(path))
    require(form.get("name") and form.get("description"), path, "missing name or description")
    fields = {}
    labels = set()
    for item in form["body"]:
        attrs = item["attributes"]
        if item["type"] == "markdown":
            require(attrs.get("value"), path, "missing markdown text")
            continue
        key, label = item.get("id"), attrs.get("label")
        require(key and key not in fields, path, f"missing or duplicate field id: {key}")
        require(label and label not in labels, path, f"missing or duplicate label: {label}")
        fields[key] = item
        labels.add(label)
    for key in ("parent", "acceptance", "verification"):
        required = fields.get(key, {}).get("validations", {}).get("required")
        require(required is True, path, f"{key} must be a required field")


for name in ("bug", "feature", "task"):
    check_form(f".github/ISSUE_TEMPLATE/{name}.yml")

for path in (".github/dependabot.yml", ".github/workflows/repository.yml"):
    require(isinstance(yaml.safe_load(read(path)), dict), path, "expected a YAML mapping")

guides = {"README.md", "AGENTS.md", "CONTRIBUTING.md", "SECURITY.md", ".github/copilot-instructions.md"}
guides.update(f".github/agents/{name}.agent.md" for name in ("architecture", "avalonia", "inference", "review"))
guides.update(f".github/instructions/{name}.instructions.md" for name in ("architecture", "avalonia", "csharp", "testing"))
for path in sorted(guides):
    require(path in files, path, "missing contributor guidance")

template = ".github/pull_request_template.md"
headings = read(template).splitlines()
for heading in ("Issue and scope", "Acceptance and verification", "Impact", "Handoff"):
    require(f"## {heading}" in headings, template, f"missing section: {heading}")

for path in sorted(files):
    if not path.endswith(".md"):
        continue
    text = read(path)
    if path.endswith((".agent.md", ".instructions.md")):
        header, separator, text = text.partition("\n---\n")
        require(header.startswith("---\n") and separator and text.strip(),
                path, "expected front matter and guidance")
        metadata = yaml.safe_load(header)
        key = "description" if path.endswith(".agent.md") else "applyTo"
        require(isinstance(metadata.get(key), str) and metadata[key].strip(), path, f"missing {key}")
    check_links(path, text)

png = "assets/Orsetto-Cub.png"
require(png in files, png, "missing logo")
with Image.open(png, formats=["PNG"]) as image:
    image.verify()
svg = "assets/Orsetto-Cub.svg"
root = ElementTree.fromstring(read(svg))
require(root.tag == "{http://www.w3.org/2000/svg}svg" and len(root), svg, "expected a nonempty SVG")
print("Contributor metadata, local links and Orsetto logos passed.")
