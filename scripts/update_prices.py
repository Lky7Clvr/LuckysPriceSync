#!/usr/bin/env python3
"""
Fetches WoW Forever Auction House prices from Blizzard's official API
and writes secret-free LivePrices-us.lua and LivePrices-eu.lua files
plus a small status.json summary.

Uses Python standard library only. Reads secrets exclusively from environment:
  BLIZZARD_CLIENT_ID
  BLIZZARD_CLIENT_SECRET
"""

from __future__ import annotations

import base64
import datetime as dt
import gzip
import json
import os
import sys
import time
import urllib.error
import urllib.parse
import urllib.request
from pathlib import Path
from typing import Dict, List, Optional, Tuple

RULESETS: List[Tuple[str, int]] = [
    ("PvP", 1),
    ("Normal", 2),
    ("RP", 3),
    ("Hardcore", 4),
    ("RPPvP", 15),
]
FACTIONS = ["Alliance", "Horde"]
REGIONS = ["us", "eu"]


def get_oauth_token(client_id: str, client_secret: str) -> str:
    url = "https://oauth.battle.net/token"
    raw = f"{client_id}:{client_secret}".encode("utf-8")
    b64 = base64.b64encode(raw).decode("ascii")
    data = urllib.parse.urlencode({"grant_type": "client_credentials"}).encode("utf-8")
    req = urllib.request.Request(
        url,
        data=data,
        method="POST",
        headers={
            "Authorization": f"Basic {b64}",
            "Content-Type": "application/x-www-form-urlencoded",
        },
    )
    with urllib.request.urlopen(req, timeout=30) as resp:
        payload = json.loads(resp.read().decode("utf-8"))
        token = payload.get("access_token")
        if not token:
            raise RuntimeError("Missing access_token in Blizzard OAuth response.")
        return token


def fetch_json(url: str, token: str) -> dict | list:
    req = urllib.request.Request(
        url,
        headers={
            "Authorization": f"Bearer {token}",
            "Accept": "application/json",
            "Accept-Encoding": "gzip",
        },
    )
    with urllib.request.urlopen(req, timeout=60) as resp:
        body = resp.read()
        if resp.headers.get("Content-Encoding", "").lower() == "gzip":
            body = gzip.decompress(body)
        return json.loads(body.decode("utf-8"))


def add_str(obj: dict, key: str, parts: List[str]) -> None:
    val = obj.get(key)
    if isinstance(val, str):
        parts.append(val)
    elif isinstance(val, dict) and isinstance(val.get("en_US"), str):
        parts.append(val["en_US"])


def extract_houses(root: dict | list) -> List[Tuple[int, str, str]]:
    arr = None
    if isinstance(root, list):
        arr = root
    elif isinstance(root, dict):
        for k in ("auctions", "auction_houses", "houses", "connected_realms"):
            if isinstance(root.get(k), list):
                arr = root[k]
                break

    if not arr:
        return []

    out: List[Tuple[int, str, str]] = []
    for item in arr:
        if not isinstance(item, dict):
            continue
        hid = item.get("id")
        if not isinstance(hid, int):
            continue
        parts: List[str] = []
        for field in ("name", "label", "description", "type"):
            add_str(item, field, parts)
        fac = item.get("faction")
        if isinstance(fac, str):
            parts.append(fac)
        elif isinstance(fac, dict):
            add_str(fac, "type", parts)
            add_str(fac, "name", parts)
        label = " ".join(p.strip() for p in parts if p and p.strip()) or "unnamed"
        out.append((hid, label.lower(), label))
    return out


def match_house(houses: List[Tuple[int, str, str]], faction: str) -> Optional[Tuple[int, str, str]]:
    f = faction.lower()
    other = "horde" if f == "alliance" else "alliance"
    for h in houses:
        if f in h[1] and other not in h[1]:
            return h
    for h in houses:
        if f in h[1]:
            return h
    if len(houses) == 1:
        return houses[0]
    for h in houses:
        if "neutral" in h[1] or "shared" in h[1]:
            return h
    return None


def merge_prices(payload: dict | list, lowest: Dict[int, int]) -> int:
    if not isinstance(payload, dict):
        return 0
    auctions = payload.get("auctions")
    if not isinstance(auctions, list):
        return 0

    seen = 0
    for auc in auctions:
        if not isinstance(auc, dict):
            continue
        seen += 1
        item = auc.get("item")
        if not isinstance(item, dict):
            continue
        item_id = item.get("id")
        if not isinstance(item_id, int) or item_id <= 0:
            continue

        qty = auc.get("quantity")
        if not isinstance(qty, int) or qty <= 0:
            qty = 1

        unit = auc.get("unit_price")
        if isinstance(unit, int) and unit > 0:
            price = unit
        else:
            buyout = auc.get("buyout")
            if isinstance(buyout, int) and buyout > 0:
                price = max(1, buyout // qty) if qty > 1 else buyout
            else:
                continue

        prev = lowest.get(item_id)
        if prev is None or price < prev:
            lowest[item_id] = price
    return seen


def write_lua(path: Path, generated_at: int, region: str, houses: Dict[str, Dict[int, int]]) -> None:
    utc_str = dt.datetime.fromtimestamp(generated_at, tz=dt.timezone.utc).strftime("%Y-%m-%d %H:%M:%SZ")
    lines = [
        f"-- Auto-generated by Lucky's Price Sync GitHub Feed ({region.upper()})",
        f"-- Generated UTC: {utc_str}",
        "local _, ns = ...",
        "if not ns or not ns.LoadLuckyPrices then return end",
        f"ns.LoadLuckyPrices({generated_at}, {{",
    ]
    for key in sorted(houses.keys()):
        lines.append(f'  ["{key}"] = {{')
        lines.append(f"    ts = {generated_at},")
        lines.append("    items = {")
        items = sorted(houses[key].items())
        for i in range(0, len(items), 12):
            chunk = "".join(f"[{iid}]={price}," for iid, price in items[i : i + 12])
            lines.append(f"      {chunk}")
        lines.append("    },")
        lines.append("  },")
    lines.append("})")
    path.write_text("\n".join(lines) + "\n", encoding="utf-8")


def main() -> int:
    client_id = os.environ.get("BLIZZARD_CLIENT_ID", "").strip()
    client_secret = os.environ.get("BLIZZARD_CLIENT_SECRET", "").strip()
    if not client_id or not client_secret:
        print("ERROR: BLIZZARD_CLIENT_ID and BLIZZARD_CLIENT_SECRET must be set.", file=sys.stderr)
        return 1

    out_dir = Path(sys.argv[1]) if len(sys.argv) > 1 else Path("out")
    out_dir.mkdir(parents=True, exist_ok=True)

    token = get_oauth_token(client_id, client_secret)
    generated_at = int(time.time())
    summary = {"generatedAt": generated_at, "regions": {}}
    wrote_any = False

    for region in REGIONS:
        api_host = f"https://{region}.api.blizzard.com"
        ns = f"dynamic-forever-{region}"
        region_houses: Dict[str, Dict[int, int]] = {}
        region_counts: Dict[str, int] = {}

        for ruleset_key, ruleset_id in RULESETS:
            idx_url = f"{api_host}/data/wow/ruleset/{ruleset_id}/auctions/?namespace={ns}"
            try:
                idx_data = fetch_json(idx_url, token)
            except urllib.error.HTTPError as e:
                print(f"[{region}] {ruleset_key} index HTTP {e.code}: {e.reason}")
                continue
            except Exception as e:
                print(f"[{region}] {ruleset_key} index error: {e}")
                continue

            houses = extract_houses(idx_data)
            if not houses:
                print(f"[{region}] {ruleset_key}: no auction houses returned.")
                continue

            for faction in FACTIONS:
                matched = match_house(houses, faction)
                if not matched:
                    avail = ", ".join(f"#{h[0]}({h[2]})" for h in houses)
                    print(f"[{region}] {ruleset_key}-{faction}: unmatched. Available: {avail}")
                    continue

                hid = matched[0]
                lowest: Dict[int, int] = {}
                gen_seen = 0
                com_seen = 0

                for kind, suffix in (("general", ""), ("commodities", "/commodities")):
                    url = f"{api_host}/data/wow/ruleset/{ruleset_id}/auctions/{hid}{suffix}?namespace={ns}"
                    try:
                        payload = fetch_json(url, token)
                        cnt = merge_prices(payload, lowest)
                        if kind == "general":
                            gen_seen = cnt
                        else:
                            com_seen = cnt
                    except urllib.error.HTTPError as e:
                        print(f"[{region}] {ruleset_key}-{faction} {kind} HTTP {e.code}")
                    except Exception as e:
                        print(f"[{region}] {ruleset_key}-{faction} {kind} error: {e}")

                if lowest:
                    house_key = f"{ruleset_key}-{faction}"
                    region_houses[house_key] = lowest
                    region_counts[house_key] = len(lowest)
                    print(f"[{region}] {house_key}: {len(lowest)} items (gen={gen_seen}, com={com_seen})")

        if region_houses:
            write_lua(out_dir / f"LivePrices-{region}.lua", generated_at, region, region_houses)
            summary["regions"][region] = region_counts
            wrote_any = True
        else:
            print(f"[{region}] WARNING: no houses synced.")

    (out_dir / "status.json").write_text(json.dumps(summary, indent=2) + "\n", encoding="utf-8")
    if not wrote_any:
        print("ERROR: No WoW Forever price data was synced for any region.", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
