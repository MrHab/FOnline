"""Guarded promotion of native-reviewed corpse bindings into ordinary play.

Default is a read-only preview. --install changes only CorpseBindings/catalog.json
after freshly rechecking the selected native reports and installed binary bytes.
Gari is deliberately outside this eight-creature/human-equipment contract.
"""

import argparse
import hashlib
import json
import os
from pathlib import Path

from aggregate_corpse_native_acceptance import CATALOG, REVIEW, assemble, read_json


SPECIES = {"burned", "fold", "rykhlyak", "listener", "mourner",
           "lantern", "dustling", "rat"}


def sha(data):
    return hashlib.sha256(data).hexdigest()


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--selections", type=Path, default=REVIEW / "acceptance-selections.json")
    parser.add_argument("--install", action="store_true", help="Promote only after all native gates pass")
    args = parser.parse_args()
    selections = read_json(args.selections)
    acceptance = assemble(selections)
    if acceptance["status"] != "PASS":
        print(json.dumps({"status": "REFUSED", "reason": "native acceptance incomplete",
                          "creatures": acceptance["creatureCoverage"],
                          "human": {"status": acceptance["human"]["status"],
                                    "observedUnionCount": acceptance["human"]["observedUnionCount"]}}))
        return 2
    if {item["species"] for item in acceptance["creatures"]} != SPECIES:
        raise ValueError("Selected creature identities differ from eight-species contract")
    if acceptance["creatureCoverage"]["passedCases"] != 64 or acceptance["human"]["observedUnionCount"] != 42:
        raise ValueError("Native case/key coverage is incomplete")
    dormant = set(acceptance["human"]["dormantKeys"])
    if len(dormant) != 2:
        raise ValueError("Expected exactly two dormant human masks")
    original = CATALOG.read_bytes()
    catalog = json.loads(original.decode("utf-8-sig"))
    creature_entries = [entry for entry in catalog["entries"] if entry["key"].split("|")[0] in SPECIES]
    human_entries = [entry for entry in catalog["entries"] if entry["key"].startswith("human|")]
    if len(creature_entries) != 8 or len(human_entries) != 44:
        raise ValueError("Installed catalog must contain one entry per creature and all 44 human keys")
    changed = []
    for entry in catalog["entries"]:
        species = entry["key"].split("|")[0]
        if species in SPECIES or species == "human" and entry["key"] not in dormant:
            if entry.get("authoring") is not False:
                entry["authoring"] = False
                changed.append(entry["key"])
        elif species == "human" and entry["key"] in dormant:
            if entry.get("authoring") is not True:
                entry["authoring"] = True
                changed.append(entry["key"])
    plan = {"status": "READY", "creatureCases": 64, "humanRuntimeKeys": 42,
            "sourceCatalogSHA256": sha(original), "changedKeys": len(changed),
            "dormantMasksStillGated": sorted(dormant), "gariUnchanged": True}
    if not args.install:
        print(json.dumps(plan))
        return 0
    if CATALOG.read_bytes() != original:
        raise RuntimeError("Catalog changed during native acceptance; retry from fresh reports")
    encoded = (json.dumps(catalog, ensure_ascii=False, indent=2) + "\n").encode("utf-8")
    temporary = CATALOG.with_name(CATALOG.name + ".acceptance-tmp")
    try:
        temporary.write_bytes(encoded)
        os.replace(temporary, CATALOG)
    finally:
        if temporary.exists():
            temporary.unlink()
    plan["status"] = "INSTALLED"
    plan["installedCatalogSHA256"] = sha(encoded)
    print(json.dumps(plan))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
