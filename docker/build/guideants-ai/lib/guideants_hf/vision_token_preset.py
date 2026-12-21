"""Per-alias vision token presets for router child instances."""

from __future__ import annotations

import re

from guideants_hf.router_mmproj import preset_disables_mmproj

VISION_TOKEN_PRESET_KEYS = frozenset({"image-min-tokens", "image-max-tokens"})

# Gemma 4 mmproj caps image_max_pixels at 645120; 645120 / 2304 = 280 tokens.
GEMMA_IMAGE_MIN_TOKENS = "280"
GEMMA_IMAGE_MAX_TOKENS = "280"

# Qwen-VL grounding accuracy needs a higher floor than Gemma supports.
QWEN_IMAGE_MIN_TOKENS = "1024"

GLIMMER_IMAGE_MIN_TOKENS = "1024"
GLIMMER_IMAGE_MAX_TOKENS = "4096"


def strip_vision_token_extras(extras: dict[str, str]) -> None:
    for key in list(extras.keys()):
        if key.strip().lower() in VISION_TOKEN_PRESET_KEYS:
            del extras[key]


def apply_alias_vision_token_preset(alias: str, preset: dict[str, str]) -> dict[str, str]:
    """Preserve user-supplied vision token keys; apply family defaults only as a fill.

    Vision token settings are operator-owned: a value the caller explicitly sent
    (editor preset, manifest default, curated install) is never discarded. Family
    defaults below only fill a key that was not supplied, so new model families
    work without a code change and known families get a sane baseline.

    Gemma 4 mmproj caps image_max_pixels at 645120; 645120 / 2304 = 280 tokens.
    Qwen-VL grounding accuracy needs a higher floor than Gemma supports.
    Muse Glimmer 1.5 caps visual tokens at 4096 per image (model card);
    1024 is the standard floor used by the other vision families.
    """
    normalized = {
        key: value
        for key, value in preset.items()
        if key.strip().lower() not in VISION_TOKEN_PRESET_KEYS
    }
    # Re-add the caller-supplied vision token keys verbatim (key case preserved).
    for key, value in preset.items():
        if key.strip().lower() in VISION_TOKEN_PRESET_KEYS:
            normalized[key.strip()] = value
    if preset_disables_mmproj(normalized):
        return {
            key: value
            for key, value in normalized.items()
            if key.strip().lower() not in VISION_TOKEN_PRESET_KEYS
        }
    alias_lower = alias.strip().lower()
    if re.search(r"qwen", alias_lower):
        normalized.setdefault("image-min-tokens", QWEN_IMAGE_MIN_TOKENS)
    elif re.search(r"gemma", alias_lower):
        normalized.setdefault("image-min-tokens", GEMMA_IMAGE_MIN_TOKENS)
        normalized.setdefault("image-max-tokens", GEMMA_IMAGE_MAX_TOKENS)
    elif re.search(r"glimmer", alias_lower):
        normalized.setdefault("image-min-tokens", GLIMMER_IMAGE_MIN_TOKENS)
        normalized.setdefault("image-max-tokens", GLIMMER_IMAGE_MAX_TOKENS)
    return normalized


def normalize_router_ini_text(text: str) -> str:
    """Rewrite router-models.ini with per-alias vision token normalization."""
    lines = text.splitlines()
    output: list[str] = []
    current_alias: str | None = None
    section_lines: list[str] = []

    def flush_section() -> None:
        nonlocal section_lines, current_alias
        if current_alias is None:
            return

        extras: dict[str, str] = {}
        cleaned: list[str] = []
        for raw_line in section_lines:
            stripped = raw_line.strip()
            if stripped.startswith("#") or stripped.startswith(";"):
                cleaned.append(raw_line)
                continue
            if "=" in stripped:
                key, value = stripped.split("=", 1)
                key_raw = key.strip()
                key_lower = key_raw.lower()
                if key_lower in VISION_TOKEN_PRESET_KEYS:
                    continue
                if key_lower not in {"model", "mmproj", "version"}:
                    extras[key_raw] = value.strip()
                cleaned.append(raw_line)
                continue
            cleaned.append(raw_line)

        normalized_extras = apply_alias_vision_token_preset(current_alias, extras)
        if preset_disables_mmproj(extras):
            normalized_extras = {
                key: value
                for key, value in normalized_extras.items()
                if key.strip().lower() not in VISION_TOKEN_PRESET_KEYS
            }
        vision_keys = {
            key.lower()
            for key in normalized_extras
            if key.lower() in VISION_TOKEN_PRESET_KEYS
        }
        if vision_keys:
            cleaned = [
                line
                for line in cleaned
                if not (
                    "=" in line.strip()
                    and line.strip().split("=", 1)[0].strip().lower() in vision_keys
                )
            ]
            insert_at = 1 if cleaned and cleaned[0].strip().startswith("[") else 0
            for key in sorted(normalized_extras.keys()):
                if key.lower() in VISION_TOKEN_PRESET_KEYS:
                    cleaned.insert(insert_at, f"{key} = {normalized_extras[key]}")
                    insert_at += 1

        output.extend(cleaned)
        section_lines = []
        current_alias = None

    for raw_line in lines:
        stripped = raw_line.strip()
        if stripped.startswith("[") and stripped.endswith("]"):
            flush_section()
            current_alias = stripped[1:-1].strip()
            section_lines = [raw_line]
            continue

        if current_alias is None:
            output.append(raw_line)
            continue

        section_lines.append(raw_line)

    flush_section()

    if not output:
        return ""
    return "\n".join(output) + "\n"
