import re, sys
PG = r"D:\Projects\dotnetschool\dotnet\src\Pencil2.Infrastructure.PostgreSql\Migrations\Pencil2DbContextModelSnapshot.cs"
SQ = r"D:\Projects\dotnetschool\dotnet\src\Pencil2.Infrastructure\Migrations\Pencil2DbContextModelSnapshot.cs"
pg = open(PG, encoding="utf-8").read()
sq = open(SQ, encoding="utf-8").read()
for label, pat in [
    ("tables", r'ToTable\("([^"]+)"'),
    ("indexNames", r'HasDatabaseName\("([^"]+)"'),
    ("checks", r'HasCheckConstraint\("([^"]+)"'),
]:
    a = set(re.findall(pat, pg)); b = set(re.findall(pat, sq))
    print(label, "PGonly=", sorted(a-b))
    print(label, "SQonly=", sorted(b-a))
    print(label, "counts PG/SQ =", len(a), len(b))
# unique index filters
for label, t in [("PG", pg), ("SQ", sq)]:
    filters = re.findall(r'HasFilter\("([^"]+)"\)', t)
    print(label, "filters=", len(filters))
