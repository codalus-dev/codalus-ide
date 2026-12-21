#!/usr/bin/env python3
"""Compiles the Kubernetes API's OpenAPI v3 documents into the schema the markup host bundles (M79b, ADR 0143).

Usage: python3 eng/kubernetes-schema.py <tag> [output]

Downloads the release's `api/openapi-spec/swagger.json` to learn its group versions, then each group
version's `api/openapi-spec/v3/<path>_openapi.json` (`api__v1`, `apis__apps__v1`, …) from
raw.githubusercontent.com, and writes `src/Codalus.Markup.Host/Schemas/kubernetes.json.gz` (or `output`;
plain JSON when it doesn't end in `.gz`): one OpenAPI v3 document, `{"version": tag, "components":
{"schemas": {...}}}`, the union of every group version's schemas, with only the keywords the host reads
(the paths, defaults, examples and list/patch hints dropped), keys sorted, one schema a line, gzipped
without a name or a time, so the same tag gives the same bytes. The host reads it exactly as it reads a
cluster's own `/openapi/v3` documents (`KubernetesSchemas`). The Kubernetes API's specification is
Apache-2.0 (The Kubernetes Authors). Example: python3 eng/kubernetes-schema.py v1.38.0
"""

import gzip
import io
import json
import os
import sys
import urllib.request

KEEP = {
    "$ref", "allOf", "anyOf", "oneOf", "description", "type", "format", "properties", "items",
    "additionalProperties", "required", "enum",
    "x-kubernetes-group-version-kind", "x-kubernetes-preserve-unknown-fields", "x-kubernetes-int-or-string",
    "x-kubernetes-embedded-resource",
}


def fetch(url):
    with urllib.request.urlopen(url, timeout=60) as response:
        return json.load(response)


def trim(node):
    if isinstance(node, list):
        return [trim(item) for item in node]
    if not isinstance(node, dict):
        return node
    result = {}
    for key, value in node.items():
        if key == "properties":
            result[key] = {name: trim(schema) for name, schema in value.items()}
        elif key in ("x-kubernetes-group-version-kind", "enum", "required"):
            result[key] = value
        elif key in KEEP:
            result[key] = trim(value)
    return result


def main():
    if len(sys.argv) < 2:
        print(__doc__)
        sys.exit(2)
    tag = sys.argv[1]
    root = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
    output = sys.argv[2] if len(sys.argv) > 2 else os.path.join(root, "src", "Codalus.Markup.Host", "Schemas", "kubernetes.json.gz")
    base = f"https://raw.githubusercontent.com/kubernetes/kubernetes/{tag}/api/openapi-spec"

    versions = set()
    for definition in fetch(f"{base}/swagger.json")["definitions"].values():
        for gvk in definition.get("x-kubernetes-group-version-kind", []):
            versions.add((gvk["group"], gvk["version"]))

    schemas = {}
    for group, version in sorted(versions):
        name = f"api__{version}" if group == "" else f"apis__{group}__{version}"
        try:
            document = fetch(f"{base}/v3/{name}_openapi.json")
        except urllib.error.HTTPError as error:
            if error.code == 404:
                continue  # a group version only the aggregated v2 document lists (meta/v1's WatchEvent)
            raise
        for schema_name, schema in document.get("components", {}).get("schemas", {}).items():
            schemas[schema_name] = trim(schema)
        print(f"{name}: {len(document.get('components', {}).get('schemas', {}))} schemas", file=sys.stderr)

    version = tag.lstrip("v").rsplit(".", 1)[0]
    lines = [f'{{"version":{json.dumps(version)},"components":{{"schemas":{{']
    names = sorted(schemas)
    for i, schema_name in enumerate(names):
        separator = "," if i < len(names) - 1 else ""
        lines.append(f"{json.dumps(schema_name)}:{json.dumps(schemas[schema_name], sort_keys=True, separators=(',', ':'), ensure_ascii=False)}{separator}")
    lines.append("}}}")
    text = "\n".join(lines) + "\n"

    if output.endswith(".gz"):
        buffer = io.BytesIO()
        with gzip.GzipFile(filename="", mode="wb", fileobj=buffer, mtime=0, compresslevel=9) as stream:
            stream.write(text.encode("utf-8"))
        with open(output, "wb") as stream:
            stream.write(buffer.getvalue())
    else:
        with open(output, "w", encoding="utf-8") as stream:
            stream.write(text)
    print(f"{output}: {len(names)} schemas, {os.path.getsize(output)} bytes", file=sys.stderr)


if __name__ == "__main__":
    main()
