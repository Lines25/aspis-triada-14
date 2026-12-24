#!/usr/bin/env python3
"""
Fails when a change removes an entity or tile prototype that a map in the repository still uses,
without a migration for it. Warns when no repository map uses it, since saved ships still may, and
when a map still holds a removed id of another prototype kind.

Maps and saved ships hold prototype ids as plain text. The engine refuses the whole load when an entity id no longer
resolves, unless a migration file renames or deletes it, and a tile id needs a tileAlias. Other
prototype kinds have no migration, so those are only flagged for review. Also checks the migration
files and tile aliases themselves, since a release build never does: MapMigrationSystem only asserts
its targets in DEBUG, and a key repeated across two files throws on every map load.

Usage: check_prototype_migrations.py <base-ref> [<head-ref> | WORKTREE]
The head defaults to HEAD; WORKTREE checks uncommitted edits on disk.
"""

import fnmatch
import os
import re
import subprocess
import sys

import yaml

PROTOTYPES = "Resources/Prototypes"
RESOURCES = "Resources"
# The migration file list is read from here, so the check loads exactly what the engine loads.
MIGRATION_SOURCE = "Content.Server/Maps/MapMigrationSystem.cs"
MIGRATION_GLOB = "*migration.yml"
TILE_ALIASES = "Resources/Prototypes/Tiles/tile_migrations.yml"
# Kinds handled by their own rules; every other kind only gets a warning.
MIGRATED_KINDS = {"entity", "tile", "tileAlias"}
# Kinds whose removals never need a warning.
QUIET_KINDS: set[str] = set()
# Map keys whose values are display text, not prototype ids.
TEXT_KEYS = {"proto", "name", "desc"}
SHOWN_REFS = 5
WORKTREE = "WORKTREE"


class ConfigError(Exception):
    pass


class _Loader(yaml.CSafeLoader if hasattr(yaml, "CSafeLoader") else yaml.SafeLoader):
    pass


# Prototype files use !type: tags; their payload never holds a prototype id.
_Loader.add_multi_constructor("!", lambda loader, suffix, node: None)


def git(*args: str) -> str:
    return subprocess.run(["git", *args], check=True, encoding="utf-8", errors="replace",
                          stdout=subprocess.PIPE).stdout


_cat_file: subprocess.Popen | None = None


def read_blob(ref: str, path: str) -> str | None:
    """File contents at a ref, or on disk when ref is WORKTREE. One cat-file pipe serves every read."""
    if ref == WORKTREE:
        try:
            with open(path, encoding="utf-8", errors="replace") as f:
                raw = f.read()
        except FileNotFoundError:
            return None
    else:
        global _cat_file
        if _cat_file is None:
            _cat_file = subprocess.Popen(["git", "cat-file", "--batch"],
                                         stdin=subprocess.PIPE, stdout=subprocess.PIPE)
        _cat_file.stdin.write(f"{ref}:{path}\n".encode())
        _cat_file.stdin.flush()
        header = _cat_file.stdout.readline().split()
        if len(header) != 3:
            return None
        raw = _cat_file.stdout.read(int(header[2])).decode("utf-8", errors="replace")
        _cat_file.stdout.read(1)
    return raw.lstrip("﻿").replace("\r\n", "\n")


class Proto:
    __slots__ = ("abstract", "target", "path")

    def __init__(self, abstract: bool, target: str | None, path: str):
        self.abstract = abstract
        self.target = target
        self.path = path


def prototypes(text: str, path: str) -> dict[tuple[str, str], Proto]:
    """Every prototype in one file, keyed by (kind, id)."""
    try:
        docs = yaml.load(text, Loader=_Loader)
    except yaml.YAMLError:
        return _prototypes_loose(text, path)

    protos = {}
    for doc in docs if isinstance(docs, list) else []:
        if isinstance(doc, dict) and doc.get("type") and doc.get("id"):
            target = doc.get("target")
            protos[(str(doc["type"]), str(doc["id"]))] = Proto(
                bool(doc.get("abstract")), str(target) if target is not None else None, path)
    return protos


def _prototypes_loose(text: str, path: str) -> dict[tuple[str, str], Proto]:
    """Line scan for a file the YAML parser rejects, so a typo elsewhere cannot hide a removal."""
    protos = {}
    for chunk in re.split(r"^- ", text, flags=re.M)[1:]:
        fields = {}
        for i, line in enumerate(chunk.split("\n")):
            if i > 0:
                if not line.startswith("  ") or line.startswith("   "):
                    continue
                line = line[2:]
            match = re.match(r"^([A-Za-z]+):\s*(.*?)\s*(#.*)?$", line)
            if match:
                fields[match.group(1)] = match.group(2).strip("\"'")
        if fields.get("type") and fields.get("id"):
            protos[(fields["type"], fields["id"])] = Proto(
                fields.get("abstract", "").lower() == "true", fields.get("target") or None, path)
    return protos


def prototype_files(ref: str) -> list[str]:
    if ref == WORKTREE:
        out = git("ls-files", "-z", "--cached", "--others", "--exclude-standard", "--", PROTOTYPES)
    else:
        out = git("ls-tree", "-r", "--name-only", "-z", ref, "--", PROTOTYPES)
    return [p for p in out.split("\0") if p.endswith((".yml", ".yaml"))]


def _strip_cs_comments(text: str) -> str:
    """Drops // and /* */ comments outside string and char literals."""
    out = []
    i, n = 0, len(text)
    while i < n:
        c = text[i]
        if c in "\"'":
            j = i + 1
            while j < n and text[j] != c and text[j] != "\n":
                j += 2 if text[j] == "\\" else 1
            out.append(text[i:j + 1])
            i = j + 1
        elif text.startswith("//", i):
            j = text.find("\n", i)
            i = n if j < 0 else j
        elif text.startswith("/*", i):
            j = text.find("*/", i + 2)
            i = n if j < 0 else j + 2
        else:
            out.append(c)
            i += 1
    return "".join(out)


def migration_files(ref: str) -> list[str]:
    """MapMigrationSystem.MigrationFiles at a ref, as repository paths."""
    source = read_blob(ref, MIGRATION_SOURCE)
    if source is None:
        raise ConfigError(f"{MIGRATION_SOURCE} not found; cannot read the migration file list.")

    match = re.search(r"\bMigrationFiles\s*=\s*(?:new\s*(?:string\s*)?\[\s*\]\s*)?(\{.*?\}|\[.*?\])\s*;",
                      _strip_cs_comments(source), flags=re.S)
    if match is None:
        raise ConfigError(f"No MigrationFiles initializer found in {MIGRATION_SOURCE}; "
                          f"update check_prototype_migrations.py to read the new declaration.")

    files = [f"{RESOURCES}/{p.lstrip('/')}" for p in re.findall(r'"((?:[^"\\]|\\.)*)"', match.group(1))]
    if not files:
        raise ConfigError(f"MigrationFiles in {MIGRATION_SOURCE} is empty.")
    return files


def resource_migration_files(ref: str) -> list[str]:
    """Top-level Resources files matching the workflow's migration path filter."""
    if ref == WORKTREE:
        names = os.listdir(RESOURCES) if os.path.isdir(RESOURCES) else []
        paths = [f"{RESOURCES}/{name}" for name in names if os.path.isfile(f"{RESOURCES}/{name}")]
    else:
        paths = git("ls-tree", "--name-only", "-z", ref, "--", f"{RESOURCES}/").split("\0")
    return [p for p in paths if p and fnmatch.fnmatch(os.path.basename(p), MIGRATION_GLOB)]


def migration_entries(ref: str, files: list[str]) -> list[tuple[str, int, str, str]]:
    """(file, line, key, value) for every entry, read line by line so a repeated key is not merged away."""
    entries = []
    for path in files:
        text = read_blob(ref, path)
        if text is None:
            continue
        for number, line in enumerate(text.split("\n"), start=1):
            match = re.match(r"^([^\s#][^:]*?):\s*(.*?)\s*(#.*)?$", line)
            if match:
                entries.append((path, number, match.group(1).strip(), match.group(2).strip()))
    return entries


def _grep(ref: str, args: list[str], stdin: str | None = None) -> list[str]:
    """git grep over Resources outside Prototypes at a ref, with the ref prefix stripped from each line."""
    cmd = ["git", "grep", "--untracked", *args] if ref == WORKTREE else ["git", "grep", *args, ref]
    cmd += ["--", RESOURCES, f":(exclude){PROTOTYPES}"]
    result = subprocess.run(cmd, input=stdin, encoding="utf-8", errors="replace",
                            stdout=subprocess.PIPE)
    if result.returncode not in (0, 1):
        raise subprocess.CalledProcessError(result.returncode, cmd)
    prefix = "" if ref == WORKTREE else f"{ref}:"
    return [line[len(prefix):] if prefix and line.startswith(prefix) else line
            for line in result.stdout.splitlines()]


def map_files(ref: str) -> set[str]:
    """Every map in the repository: a yml outside Prototypes with a top-level tilemap."""
    return {p for p in _grep(ref, ["-l", "-E", "^tilemap:"]) if p.endswith((".yml", ".yaml"))}


def map_lines(ref: str, maps: set[str], patterns: set[str]) -> list[tuple[str, int, str]]:
    """(map, line, text) for every map line holding any of the fixed-string patterns."""
    if not patterns or not maps:
        return []
    hits = []
    for line in _grep(ref, ["-n", "-F", "-f", "-"], "\n".join(sorted(patterns)) + "\n"):
        path, number, text = line.split(":", 2)
        if path in maps:
            hits.append((path, int(number), text.rstrip("\r")))
    return hits


def entity_refs(ref: str, maps: set[str], ids: set[str]) -> dict[str, list[tuple[str, int]]]:
    """Map lines that place each entity id: '- proto: <id>' heads its group in map formats 6 and 7."""
    refs: dict[str, list[tuple[str, int]]] = {}
    for path, number, text in map_lines(ref, maps, {f"- proto: {i}" for i in ids}):
        match = re.fullmatch(r"- proto: [\"']?(.+?)[\"']?\s*", text)
        if match and match.group(1) in ids:
            refs.setdefault(match.group(1), []).append((path, number))
    return refs


def tile_refs(ref: str, maps: set[str], ids: set[str]) -> dict[str, list[tuple[str, int]]]:
    """Tilemap lines naming each tile id: '  <n>: <id>' under the top-level tilemap."""
    refs: dict[str, list[tuple[str, int]]] = {}
    for path, number, text in map_lines(ref, maps, {f": {i}" for i in ids}):
        match = re.fullmatch(r"  \d+: (\S+)\s*", text)
        if match and match.group(1) in ids:
            refs.setdefault(match.group(1), []).append((path, number))
    return refs


def value_refs(ref: str, maps: set[str], ids: set[str]) -> dict[str, list[tuple[str, int]]]:
    """Map lines whose whole value is one of the ids, as a component field or list item would hold it."""
    refs: dict[str, list[tuple[str, int]]] = {}
    patterns = {f": {i}" for i in ids} | {f"- {i}" for i in ids}
    for path, number, text in map_lines(ref, maps, patterns):
        match = re.fullmatch(r"\s*(?:-\s+)?(?:([\w.]+):\s+)?[\"']?([^\"'\s]+)[\"']?\s*", text)
        if match and match.group(2) in ids and match.group(1) not in TEXT_KEYS:
            refs.setdefault(match.group(2), []).append((path, number))
    return refs


def describe(refs: list[tuple[str, int]]) -> str:
    shown = ", ".join(f"{path}:{number}" for path, number in refs[:SHOWN_REFS])
    return shown + (f" and {len(refs) - SHOWN_REFS} more" if len(refs) > SHOWN_REFS else "")


def map_count(refs: list[tuple[str, int]]) -> int:
    return len({path for path, _ in refs})


def main() -> int:
    if len(sys.argv) not in (2, 3):
        print(__doc__.strip())
        return 2

    base = sys.argv[1]
    head = sys.argv[2] if len(sys.argv) == 3 else "HEAD"

    try:
        files = migration_files(head)
    except ConfigError as e:
        print(f"::error file={MIGRATION_SOURCE},title=Prototype migration::{e}")
        return 2

    head_protos: dict[tuple[str, str], Proto] = {}
    for path in prototype_files(head):
        head_protos.update(prototypes(read_blob(head, path) or "", path))

    head_ids = {pid: p.abstract for (kind, pid), p in head_protos.items() if kind == "entity"}
    tiles = {pid: p.abstract for (kind, pid), p in head_protos.items() if kind == "tile"}
    aliases = {pid: p for (kind, pid), p in head_protos.items() if kind == "tileAlias"}

    entries = migration_entries(head, files)
    migrated = {key for _, _, key, _ in entries}
    errors = []
    warnings = []

    for path in resource_migration_files(head):
        if path not in files:
            errors.append((path, f"{path} is not in MapMigrationSystem.MigrationFiles, so the engine never loads it. "
                           f"Add it to {MIGRATION_SOURCE} or move its lines into a listed file."))

    # Only a file the change touched can have lost an id; the id may have moved to any other file.
    lost_entities: dict[str, tuple[str, str]] = {}
    lost_tiles: dict[str, tuple[str, str]] = {}
    lost_aliases: dict[str, str] = {}
    lost_other: dict[str, list[tuple[str, str]]] = {}
    diff_refs = [base] if head == WORKTREE else [base, head]
    changed = git("diff", "--name-only", "-z", "--no-renames", *diff_refs, "--", PROTOTYPES)
    for path in (p for p in changed.split("\0") if p.endswith((".yml", ".yaml"))):
        for (kind, proto_id), proto in prototypes(read_blob(base, path) or "", path).items():
            now = head_protos.get((kind, proto_id))
            state = "removed" if now is None else "made abstract"

            if kind == "tileAlias":
                if now is None:
                    lost_aliases[proto_id] = path
            elif proto.abstract or (now is not None and not now.abstract):
                continue
            elif kind == "entity":
                if proto_id not in migrated:
                    lost_entities[proto_id] = (path, state)
            elif kind == "tile":
                if proto_id not in aliases:
                    lost_tiles[proto_id] = (path, state)
            elif kind not in QUIET_KINDS and now is None:
                lost_other.setdefault(proto_id, []).append((path, kind))

    maps = map_files(head) if lost_entities or lost_tiles or lost_aliases or lost_other else set()
    map_errors = []

    entity_uses = entity_refs(head, maps, set(lost_entities))
    for proto_id, (path, state) in sorted(lost_entities.items()):
        if not (refs := entity_uses.get(proto_id)):
            warnings.append((path, f"Entity prototype '{proto_id}' was {state} without a migration line. No map in "
                             f"the repository uses it, but saved ships may hold it and would fail to load; add "
                             f"'{proto_id}: <NewId>' (or ': null') to Resources/triad_migration.yml if unsure."))
            continue
        errors.append((path, f"Entity prototype '{proto_id}' was {state} without a migration line, and "
                       f"{map_count(refs)} map(s) still use it: {describe(refs)}. Add '{proto_id}: <NewId>' "
                       f"(or ': null') to Resources/triad_migration.yml, or update those maps."))
        map_errors += [(ref, f"Uses entity prototype '{proto_id}', which {path} {state} without a migration line.")
                       for ref in refs]

    tile_uses = tile_refs(head, maps, set(lost_tiles) | set(lost_aliases))
    for proto_id, (path, state) in sorted(lost_tiles.items()):
        if not (refs := tile_uses.get(proto_id)):
            warnings.append((path, f"Tile '{proto_id}' was {state} without a tileAlias. No map in the repository "
                             f"uses it, but saved ships may hold it and would fail to load; add a tileAlias with "
                             f"'id: {proto_id}' and a 'target' to {TILE_ALIASES} if unsure."))
        else:
            errors.append((path, f"Tile '{proto_id}' was {state} without a tileAlias, and {map_count(refs)} map(s) "
                           f"still use it: {describe(refs)}. Add a tileAlias with 'id: {proto_id}' and a 'target' "
                           f"to {TILE_ALIASES}, or update those maps."))
            map_errors += [(ref, f"Uses tile '{proto_id}', which {path} {state} without a tileAlias.")
                           for ref in refs]
    for proto_id, path in sorted(lost_aliases.items()):
        if not (refs := tile_uses.get(proto_id)):
            warnings.append((path, f"Tile alias '{proto_id}' was removed. No map in the repository uses "
                             f"'{proto_id}', but saved ships made before the rename may still hold it; keep the "
                             f"alias if unsure."))
        else:
            errors.append((path, f"Tile alias '{proto_id}' was removed, and {map_count(refs)} map(s) still use "
                           f"'{proto_id}': {describe(refs)}. Keep the alias or update those maps."))
            map_errors += [(ref, f"Uses tile '{proto_id}', whose tileAlias {path} removed.") for ref in refs]

    for proto_id, refs in sorted(value_refs(head, maps, set(lost_other)).items()):
        for path, kind in lost_other[proto_id]:
            warnings.append((path, f"{kind} '{proto_id}' was removed, and {len(refs)} map line(s) still hold it: "
                             f"{describe(refs)}. There is no migration for {kind} ids; check those maps."))

    first_seen: dict[str, tuple[str, int]] = {}
    for path, number, key, value in entries:
        where = f"{path}:{number}"
        if key in first_seen:
            other_path, other_number = first_seen[key]
            errors.append((path, f"{where}: '{key}' is already a key at {other_path}:{other_number}. "
                           f"MapMigrationSystem adds every file into one dictionary, so a repeat throws on every map load."))
            continue
        first_seen[key] = (path, number)

        if value in ("", "null"):
            continue
        if value in migrated:
            errors.append((path, f"{where}: '{key}' points at '{value}', which is itself migrated. "
                           f"Migrations do not chain; point it at the final id."))
        elif value not in head_ids:
            errors.append((path, f"{where}: '{key}' points at '{value}', which is not an entity prototype."))
        elif head_ids[value]:
            errors.append((path, f"{where}: '{key}' points at '{value}', which is abstract and cannot be spawned."))

    # The tile map resolves each saved name through the aliases once, without checking it is still a tile.
    for alias_id, alias in aliases.items():
        target = alias.target
        if not target:
            errors.append((alias.path, f"Tile alias '{alias_id}' has no target."))
        elif target in aliases:
            errors.append((alias.path, f"Tile alias '{alias_id}' points at '{target}', which is itself an alias. "
                           f"Aliases do not chain; point it at the final tile."))
        elif target not in tiles:
            errors.append((alias.path, f"Tile alias '{alias_id}' points at '{target}', which is not a tile."))
        elif tiles[target]:
            errors.append((alias.path, f"Tile alias '{alias_id}' points at '{target}', which is abstract."))

        if tiles.get(alias_id) is False:
            errors.append((alias.path, f"Tile alias '{alias_id}' shares its id with a live tile, so every saved "
                           f"'{alias_id}' loads as '{target}'. Remove the alias or the tile."))

    for path, message in errors:
        print(f"::error file={path},title=Prototype migration::{message}")
    for (path, number), message in map_errors:
        print(f"::error file={path},line={number},title=Prototype migration::{message}")
    for path, message in warnings:
        print(f"::warning file={path},title=Prototype migration::{message}")

    print(f"Checked {len(head_ids)} entity prototypes, {len(tiles)} tiles, {len(aliases)} tile aliases, "
          f"{len(entries)} migration entries and {len(maps)} maps against {base}: {len(errors)} problem(s), {len(warnings)} warning(s).")
    return 1 if errors else 0


if __name__ == "__main__":
    sys.exit(main())
