"""FGAddon inventory: fetch only each aircraft's top-level *-set.xml (and the XML files it includes at top level) over
HTTPS, read the FlightGear ratings, FDM type, status, authors and description, and write a ranked CSV."""
import csv, re, sys, urllib.request, concurrent.futures as cf, html
BASE = "https://svn.code.sf.net/p/flightgear/fgaddon/trunk/Aircraft/"
OUT = sys.argv[1]

def get(url):
    for _ in range(3):
        try:
            with urllib.request.urlopen(url, timeout=60) as r:
                return r.read().decode("utf-8", "ignore")
        except Exception:
            pass
    return ""

def links(page):
    return [html.unescape(h) for h in re.findall(r'href="([^"?]+)"', page) if not h.startswith("..")]

def num(text, tag):
    m = re.search(r"<%s[^>]*>\s*([0-9])\s*</%s>" % (tag, tag), text, re.I)
    return int(m.group(1)) if m else None

def one(name):
    files = links(get(BASE + name + "/"))
    sets = [f for f in files if f.endswith("-set.xml")]
    xmls = [f for f in files if f.endswith(".xml")]
    text = ""
    for f in sets[:4]:
        text += get(BASE + name + "/" + f)
    # ratings and authors often live in an included common file at the top level
    for inc in set(re.findall(r'include="([^"/]+\.xml)"', text)):
        if inc in xmls:
            text += get(BASE + name + "/" + inc)
    r = {k: num(text, k) for k in ("FDM", "systems", "cockpit", "model")}
    fm = re.findall(r"<flight-model[^>]*>\s*([a-z]+)", text)
    status = re.findall(r"<status[^>]*>\s*([^<]+)", text)
    desc = re.findall(r"<description[^>]*>\s*([^<]+)", text)
    authors = re.findall(r"<author[^>]*>\s*([^<]+)", text) + re.findall(r"<name[^>]*>\s*([^<]+)", text)
    lic = "COPYING" if "COPYING" in files else ("LICENSE" if any(f.startswith("LICENSE") for f in files) else "")
    total = sum(v for v in r.values() if v is not None) if all(v is not None for v in r.values()) else None
    return dict(name=name, total=total, **r, fdm_type=",".join(sorted(set(fm))), status=status[0].strip() if status else "",
                variants=len(sets), description=desc[0].strip()[:80] if desc else "",
                authors="; ".join(dict.fromkeys(a.strip() for a in authors))[:120], licence_file=lic)

names = [l.rstrip("/") for l in links(get(BASE)) if l.endswith("/")]
with cf.ThreadPoolExecutor(6) as ex:
    rows = list(ex.map(one, names))
rows.sort(key=lambda r: (-(r["total"] or -1), r["name"]))
with open(OUT, "w", newline="") as f:
    w = csv.DictWriter(f, fieldnames=list(rows[0].keys())); w.writeheader(); w.writerows(rows)
print(len(rows), "aircraft")
