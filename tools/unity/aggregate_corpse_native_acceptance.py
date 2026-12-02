"""Summarize selected, real Unity corpse probes without rerunning Unity.

The selection manifest points at immutable-by-convention native reports. A
selected creature must have ground/slope/stairs/wall, natural and stress, all
PASS. Source files and installed binding bytes are checked against the current
authored recipe/catalog. Historical whole-catalog hashes are reported, because
adding another skin changes that hash even when a creature entry is untouched.
"""

import argparse
import gzip
import hashlib
import json
from pathlib import Path


ROOT = Path(__file__).resolve().parents[2]
REVIEW = ROOT / "art/reviews/creature-ragdoll"
RECIPE = ROOT / "art/models/creature-ragdoll/profiles.json"
CATALOG = ROOT / "unity-client/Assets/Resources/RealmOfAshes/CorpseBindings/catalog.json"
SCENARIOS = ("ground", "slope", "stairs", "wall")
EXPECTED_CASES = {(scene, stress) for scene in SCENARIOS for stress in (False, True)}


def digest(data):
    return hashlib.sha256(data).hexdigest()


def read_json(path):
    if path.suffix == ".gz":
        with gzip.open(path, "rt", encoding="utf-8-sig") as stream:
            return json.load(stream)
    return json.loads(path.read_text(encoding="utf-8-sig"))


def selected_path(value, base):
    path = (base / value).resolve()
    if not path.is_relative_to(ROOT):
        raise ValueError(f"Selection leaves repository: {value}")
    return path


def rel(path):
    return path.relative_to(ROOT).as_posix()


def close(a, b):
    try:
        return abs(float(a) - float(b)) < 0.0001
    except (TypeError, ValueError):
        return False


def profile_differences(authored, native):
    """Compare fields shared by recipe and native profile, without guessing radii."""
    differences = []
    for key in ("id", "rootBone", "modelKeys", "anatomicalMass"):
        if authored.get(key) != native.get(key):
            differences.append(key)
    for key, value in authored["timing"].items():
        if not close(value, native.get(key)):
            differences.append("timing." + key)
    authored_parts = [(part["bone"], part.get("end", "")) for part in authored["parts"]]
    native_parts = [(part["bone"], part.get("end", "")) for part in native.get("parts", [])]
    if authored_parts != native_parts:
        differences.append("orderedParts")
    if not close(authored["totalMass"], sum(part.get("mass", 0) for part in native.get("parts", []))):
        differences.append("totalMass")
    return differences


def installed_bindings(species, authored, catalog, selected_binding):
    rows = [entry for entry in catalog["entries"] if entry["key"].startswith(species + "|")]
    issues = []
    bindings = []
    if not rows:
        issues.append("No installed catalog entry")
    if selected_binding is None:
        issues.append("No frozen reviewed candidate binding selected")
        candidate_sha = None
    else:
        candidate_path = selected_path(selected_binding, ROOT)
        candidate_sha = digest(candidate_path.read_bytes()) if candidate_path.is_file() else None
        if candidate_sha is None:
            issues.append("Frozen reviewed candidate binding is missing")
    for entry in rows:
        path = ROOT / "unity-client/Assets/Resources" / (entry["path"] + ".bytes")
        item = {"key": entry["key"], "path": rel(path), "authoringOnly": bool(entry.get("authoring"))}
        if not path.is_file():
            issues.append("Missing installed binding: " + item["path"])
        else:
            data = path.read_bytes()
            item["sha256"] = digest(data)
            item["frozenCandidateSHA256"] = candidate_sha
            item["matchesFrozenReviewedCandidate"] = candidate_sha is not None and item["sha256"] == candidate_sha
            item["catalogSourceSHA256"] = entry.get("sourceSHA256")
            item["catalogGeometrySHA256"] = entry.get("geometrySHA256")
            item["catalogProfileSHA256"] = entry.get("profileSHA256")
            item["headerValid"] = data[:8] == b"ROACSK1\0"
            item["sourceMatchesRecipe"] = entry.get("sourceSHA256") == authored["sourceSHA256"]
            item["geometryMatchesBinary"] = data[8:40].hex() == entry.get("geometrySHA256")
            item["profileMatchesBinary"] = data[40:72].hex() == entry.get("profileSHA256")
            for field in ("headerValid", "sourceMatchesRecipe", "geometryMatchesBinary", "profileMatchesBinary"):
                if not item[field]:
                    issues.append(f"{entry['key']}: {field} failed")
            if not item["matchesFrozenReviewedCandidate"]:
                issues.append(f"{entry['key']}: installed bytes differ from frozen reviewed candidate")
        bindings.append(item)
    return bindings, issues


def case_images(species, case):
    scene = case["scenario"] + ("-stress" if case["stress"] else "")
    images = []
    for kind in ("desktop", "mobile", "front"):
        path = REVIEW / species / f"{scene}-{kind}.png"
        if path.is_file():
            images.append({"kind": kind, "path": rel(path), "sha256": digest(path.read_bytes())})
    return images


def summarize_creature(species, selection, authored, catalog, recipe_sha, catalog_sha):
    result = {"species": species, "selectedReport": None, "requestedReport": selection.get("report"), "status": "MISSING",
              "expectedCaseCount": 8, "selectedCaseCount": 0, "passCount": 0, "issues": []}
    report_name = selection.get("report")
    if not report_name:
        result["issues"].append("No report selected")
        return result
    path = selected_path(report_name, REVIEW)
    if not path.is_file():
        result["issues"].append("Selected native report is missing")
        return result
    report = read_json(path)
    result.update(selectedReport=rel(path), selectedReportSHA256=digest(path.read_bytes()),
                  nativeRunId=report.get("runId"), nativeRunStatus=report.get("status"),
                  nativeRecipeSHA256=report.get("recipeSHA256"),
                  nativeCatalogSHA256=report.get("runtimeCatalogSHA256"),
                  wholeRecipeHashMatchesNow=report.get("recipeSHA256") == recipe_sha,
                  wholeCatalogHashMatchesNow=report.get("runtimeCatalogSHA256") == catalog_sha)
    if report.get("status") != "PASS" and not selection.get("allowMixedRun"):
        result["issues"].append("Selected run did not PASS")
    if report.get("status") != "PASS" and selection.get("allowMixedRun"):
        result["mixedRunSelection"] = True
    cases = [case for case in report.get("cases", []) if case.get("species") == species]
    result["selectedCaseCount"] = len(cases)
    result["passCount"] = sum(case.get("status") == "PASS" for case in cases)
    actual = [(case.get("scenario"), case.get("stress")) for case in cases]
    if len(cases) != 8 or set(actual) != EXPECTED_CASES or len(set(actual)) != 8:
        result["issues"].append("Natural/stress terrain coverage is incomplete or duplicated")
    if result["passCount"] != 8:
        result["issues"].append("At least one selected native case failed")
    if any((case.get("corpseSkins") or 0) < 1 for case in cases):
        result["issues"].append("A native case did not bind a physical corpse skin")
    source = ROOT / authored["source"]
    source_sha = digest(source.read_bytes()) if source.is_file() else None
    result["source"] = {"path": authored["source"], "authoredSHA256": authored["sourceSHA256"],
                        "currentSHA256": source_sha, "nativeSHA256": sorted({str(case.get("sourceSHA256")) for case in cases})}
    if source_sha != authored["sourceSHA256"] or result["source"]["nativeSHA256"] != [source_sha]:
        result["issues"].append("Native/source/recipe fingerprint differs")
    native_profiles = [case.get("profile") for case in cases]
    if not native_profiles or any(profile != native_profiles[0] for profile in native_profiles):
        result["issues"].append("Native profile differs across selected cases")
    elif native_profiles[0] is not None:
        differences = profile_differences(authored, native_profiles[0])
        result["profileSharedFieldsMatchNow"] = not differences
        result["profileSharedFieldDifferences"] = differences
        if differences:
            result["issues"].append("Native profile differs from current authored shared fields")
    else:
        result["issues"].append("Native profile is absent")
    binding_name = selection.get("binding", f"art/models/creature-ragdoll/authoring-inputs/{species}/candidate.bytes")
    result["reviewedBinding"] = binding_name
    bindings, binding_issues = installed_bindings(species, authored, catalog, binding_name)
    result["installedBindings"] = bindings
    result["issues"].extend(binding_issues)
    fixture_name = selection.get("fixture", f"art/models/creature-ragdoll/authoring-inputs/{species}/fixture.json.gz")
    fixture_path = selected_path(fixture_name, ROOT)
    result["frozenFixture"] = fixture_name
    if not fixture_path.is_file():
        result["issues"].append("Frozen native authoring fixture is missing")
    else:
        fixture = read_json(fixture_path)
        result["frozenFixtureSHA256"] = digest(fixture_path.read_bytes())
        fixture_meshes = {mesh["key"]: mesh for mesh in fixture.get("meshes", [])}
        if fixture.get("species") != species or fixture.get("sourceSHA256") != source_sha:
            result["issues"].append("Frozen fixture source/species differs")
        if not native_profiles or fixture.get("profile") != native_profiles[0]:
            result["issues"].append("Full native profile differs from frozen binding fixture")
        for installed in bindings:
            frozen_mesh = fixture_meshes.get(installed["key"])
            if (frozen_mesh is None or frozen_mesh.get("geometrySHA256") != installed.get("catalogGeometrySHA256") or
                    frozen_mesh.get("profileSHA256") != installed.get("catalogProfileSHA256")):
                result["issues"].append("Frozen fixture mesh/profile hash differs from installed binding: " + installed["key"])
    result["cases"] = [{"scenario": case.get("scenario"), "stress": case.get("stress"),
                        "status": case.get("status"), "issues": case.get("issues", []),
                        "error": case.get("error"), "images": case_images(species, case)} for case in cases]
    result["imagesAreRunLinked"] = False
    result["status"] = "PASS" if not result["issues"] else "INCOMPLETE"
    return result


def summarize_human(selection, catalog):
    result = {"status": "INCOMPLETE", "passes": [], "issues": [], "expectedPasses": 4,
              "expectedActorsPerPass": 8, "expectedRuntimeKeys": 42}
    manifest_name = selection.get("candidateManifest")
    manifest_path = selected_path(manifest_name, REVIEW) if manifest_name else None
    if manifest_path is None or not manifest_path.is_file():
        result["issues"].append("Current candidate manifest is missing")
        expected = set()
        manifest_sha = None
    else:
        packaged_bytes = manifest_path.read_bytes()
        manifest_sha = digest(packaged_bytes.replace(b"\n", b"\r\n"))
        result["candidatePackageSHA256"] = digest(packaged_bytes)
        manifest = read_json(manifest_path)
        dormant = {entry["key"] for entry in manifest["entries"] if entry["kind"] == "mask" and
                   "-apocalypse_base_" in entry["binding"] and "base_no_feet_" not in entry["binding"]}
        expected = {entry["key"] for entry in manifest["entries"]} - dormant
        result["candidateManifest"] = rel(manifest_path)
        result["candidateManifestSHA256"] = manifest_sha
        result["dormantKeys"] = sorted(dormant)
        if len(manifest["entries"]) != 44 or len(expected) != 42 or len(dormant) != 2:
            result["issues"].append("Candidate manifest does not describe 44/42/2 keys")
        installed = {entry["key"] for entry in catalog["entries"] if entry["key"].startswith("human|")}
        if installed != {entry["key"] for entry in manifest["entries"]}:
            result["issues"].append("Installed human catalog keys differ from candidate manifest")
        catalog_by_key = {entry["key"]: entry for entry in catalog["entries"]}
        valid_installed = 0
        for candidate in manifest["entries"]:
            entry = catalog_by_key.get(candidate["key"])
            if entry is None:
                continue
            path = ROOT / "unity-client/Assets/Resources" / (entry["path"] + ".bytes")
            if not path.is_file():
                result["issues"].append("Missing installed human binding: " + candidate["key"])
                continue
            data = path.read_bytes()
            if (data[:8] != b"ROACSK1\0" or digest(data) != candidate["bindingSHA256"] or
                    data[8:40].hex() != entry.get("geometrySHA256") or
                    data[40:72].hex() != entry.get("profileSHA256") or
                    entry.get("sourceSHA256") != candidate["sourceSHA256"]):
                result["issues"].append("Installed human binding fingerprint differs: " + candidate["key"])
            else:
                valid_installed += 1
        result["installedBindingsMatchingCandidate"] = valid_installed
    union = set()
    passes = selection.get("passes", [])
    if len(passes) != 4:
        result["issues"].append("Exactly four human passes must be selected")
    expected_counts = (10, 18, 10, 18)
    for index, name in enumerate(passes):
        path = selected_path(name, REVIEW)
        item = {"pass": index, "report": rel(path), "status": "MISSING", "issues": []}
        if not path.is_file():
            item["issues"].append("Native report is missing")
        else:
            report = read_json(path)
            coverage = report.get("equipmentCoverage") or {}
            keys = coverage.get("observedCandidateKeys") or []
            actors = report.get("actors") or []
            actual_actors = {(actor.get("scenario"), actor.get("sex")) for actor in actors}
            item.update(status=report.get("status"), reportSHA256=digest(path.read_bytes()),
                        candidateManifestSHA256=report.get("candidateManifestSHA256"),
                        actorCount=len(actors), observedCandidateCount=len(keys), observedCandidateKeys=sorted(keys))
            if report.get("status") != "PASS":
                item["issues"].append("Native pass did not PASS")
            if report.get("equipmentPass") != index:
                item["issues"].append("Report equipment pass index differs")
            if report.get("candidateManifestSHA256") != manifest_sha:
                item["issues"].append("Native candidate manifest differs from current")
            if len(actors) != 8 or actual_actors != {(scene, sex) for scene in SCENARIOS for sex in ("male", "female")}:
                item["issues"].append("Both sexes on all four terrains were not observed")
            if any((actor.get("corpseSkins") or 0) < 1 for actor in actors):
                item["issues"].append("A human actor did not bind a physical corpse skin")
            if index < 4 and (len(keys) != expected_counts[index] or len(set(keys)) != len(keys)):
                item["issues"].append("Pass candidate key count differs")
            if not set(keys).issubset(expected):
                item["issues"].append("Pass includes unknown or dormant candidate keys")
            if coverage.get("runtimeReachableCandidateCount") != 42:
                item["issues"].append("Native runtime key count is not 42")
            if not item["issues"]:
                union.update(keys)
        result["passes"].append(item)
        result["issues"].extend(f"pass-{index}: {issue}" for issue in item["issues"])
    result["observedUnionKeys"] = sorted(union)
    result["observedUnionCount"] = len(union)
    result["missingRuntimeKeys"] = sorted(expected - union)
    if union != expected:
        result["issues"].append("Four passing native passes do not cover all 42 runtime keys")
    if not result["issues"]:
        result["status"] = "PASS"
    return result


def assemble(selections):
    recipe = read_json(RECIPE)
    catalog = read_json(CATALOG)
    authored = {profile["id"]: profile for profile in recipe["profiles"]}
    selected = selections.get("creatures", {})
    if set(authored) != set(selected):
        raise ValueError("Selection manifest must name exactly the eight authored creatures")
    recipe_sha = digest(RECIPE.read_bytes())
    catalog_sha = digest(CATALOG.read_bytes())
    creatures = [summarize_creature(species, selected[species], authored[species], catalog,
                                    recipe_sha, catalog_sha) for species in authored]
    human = summarize_human(selections.get("human", {}), catalog)
    creature_pass = sum(item["status"] == "PASS" for item in creatures)
    return {"schema": "roa.corpse-native-acceptance.v1", "status": "PASS" if creature_pass == 8 and human["status"] == "PASS" else "INCOMPLETE",
            "source": {"selectionManifest": rel(REVIEW / "acceptance-selections.json"),
                       "currentRecipeSHA256": recipe_sha, "currentCatalogSHA256": catalog_sha},
            "creatureCoverage": {"passedSpecies": creature_pass, "expectedSpecies": 8,
                                 "passedCases": sum(item["passCount"] for item in creatures), "expectedCases": 64},
            "creatures": creatures, "human": human,
            "limitations": ["Gallery images are present files with recorded hashes; native reports do not cryptographically bind captures to run IDs.",
                            "Whole-recipe and whole-catalog hash drift is exposed per selected native run; shared profile fields, sources and installed binding headers are checked independently.",
                            "Installed authoring-only bindings remain gated in ordinary gameplay until production acceptance is enabled."]}


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--selections", type=Path, default=REVIEW / "acceptance-selections.json")
    parser.add_argument("--output", type=Path, default=REVIEW / "acceptance-report.json")
    parser.add_argument("--no-write", action="store_true")
    args = parser.parse_args()
    report = assemble(read_json(args.selections))
    if not args.no_write:
        args.output.parent.mkdir(parents=True, exist_ok=True)
        args.output.write_text(json.dumps(report, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print(json.dumps({"status": report["status"], "creatures": report["creatureCoverage"],
                      "human": {"status": report["human"]["status"],
                                "observedUnionCount": report["human"]["observedUnionCount"]}}, ensure_ascii=False))
    return 0 if report["status"] == "PASS" else 2


if __name__ == "__main__":
    raise SystemExit(main())
