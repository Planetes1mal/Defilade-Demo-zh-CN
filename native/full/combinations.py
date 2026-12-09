"""Exact compound labels from ConquestSites, RTSConquest, ClipShare and ReplaysPage."""
from string import ascii_uppercase


def extend_messages(lookup):
    results = {}

    def chinese(source):
        for key in (source, "script\x04" + source):
            target = lookup.get(key)
            if target and target != source:
                return target
        return None

    directions = "NORTH SOUTH EAST WEST NORTHEAST NORTHWEST SOUTHEAST SOUTHWEST".split()
    points = ["CITY SQUARE", *("CITY " + d for d in directions)]
    points += [d + " " + kind for d in directions for kind in ("BRIDGE", "PASS", "HILL", "HAMLET")]
    for point in points:
        translated = chinese(point)
        if not translated:
            raise ValueError("地图点位缺少译文：" + point)
        for marker in ascii_uppercase:
            results["script\x04" + marker + "  " + point] = marker + "  " + translated

    maps = (
        "TOWNS AND TRENCHES", "DESERT TOWNS", "VILLAGES", "SNOW FARMS", "COUNTRYSIDE", "RIVERS",
        "CITY ASSAULT", "FRONTLINE ASSAULT", "AUTUMN", "DESERT", "DESERT RIVER", "MAP GENERATOR",
        "SOVIET CITY", "INDUSTRIAL TOWN", "CITY AND WORKS", "EASTERN FRONT VILLAGE", "THE CAPITAL",
        "REALISTIC AUTUMN", "CITY", "FARMLAND",
    )
    modes = (
        "SKIRMISH RTS", "DEMO SKIRMISH", "TUTORIAL", "FRONTLINES", "SANDBOX", "SKIRMISH",
        "CONQUEST", "TRENCHES", "OPERATION", "RTS", "EXPLOSION RANGE", "HOLD THE TOWN",
        "BATTLE SANDBOX", "THUMBNAIL STUDIO", "SURVIVAL", "CAMPAIGN", "BATTLE ROYALE",
        "SEARCH AND DESTROY",
    )
    for name in maps:
        for mode in modes:
            place, kind = chinese(name), chinese(mode)
            if place and kind:
                results.setdefault(name + " · " + mode, place + " · " + kind)
    for key, value in results.items():
        lookup.setdefault(key, value)
    return len(results)
