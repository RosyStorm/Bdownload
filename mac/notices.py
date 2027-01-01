"""Collect NuGet license notices for the restored package versions."""
import json
import shutil
import sys
from pathlib import Path
from xml.etree import ElementTree

assets = json.loads(Path(sys.argv[1]).read_text(encoding="utf-8-sig"))
dest = Path(sys.argv[2])
dest.mkdir()
with (dest / "packages.txt").open("w", encoding="utf-8") as manifest:
    for name, lib in sorted(assets["libraries"].items()):
        if lib["type"] != "package":
            continue
        package = next(Path(p) / lib["path"] for p in assets["packageFolders"]
                       if (Path(p) / lib["path"]).is_dir())
        meta = ElementTree.parse(next(package.glob("*.nuspec"))).find("{*}metadata")
        print(name, meta.findtext("{*}authors"), meta.findtext("{*}license") or "",
              meta.findtext("{*}projectUrl") or "", meta.findtext("{*}licenseUrl") or "",
              sep="\n", end="\n\n", file=manifest)
        for rel in lib["files"]:
            if Path(rel).name.lower().startswith(("license", "third-party", "thirdparty", "notice", "copying")):
                target = dest / lib["path"] / rel
                target.parent.mkdir(parents=True, exist_ok=True)
                shutil.copyfile(package / rel, target)
