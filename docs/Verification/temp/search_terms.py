import os
import re

base_dir = r"C:\MANOHAR\HangfireTemplate duplicate fix\HangfireTemplate -MOBH"
terms = [
    "U_SupName", "U_CstName", "U_SupId", "U_CstId", "U_SupVAT", "U_CstVAT",
    "U_SupEndpt", "U_CstEndpt", "U_SupStrt", "U_CstStrt", "U_SupCity", "U_CstCity",
    "U_SupCntPh", "U_CstCntPh", "U_SupCntEm", "U_CstCntEm",
    "AccountingSupplierParty", "AccountingCustomerParty",
    "ResolveParties", "ResolveParties_NoSwap",
    "AP_INTERCHANGED_TRN_MATCH", "AP_DIRECT_TRN_MATCH", "AP_TRN_NO_MATCH",
    "APPartyMode", "AP_PARTY_MODE", "swap", "U_SenderId", "U_RecvId",
    "Reconciliation", "Seller Name"
]

pattern = re.compile("|".join(re.escape(t) for t in terms), re.IGNORECASE)

ignore_dirs = {".git", ".vs", "bin", "obj", "packages", "backup"}
ignore_exts = {".exe", ".dll", ".zip", ".bak", ".docx", ".xlsx", ".png", ".jpg"}

results = []
for root, dirs, files in os.walk(base_dir):
    dirs[:] = [d for d in dirs if d not in ignore_dirs]
    for file in files:
        ext = os.path.splitext(file)[1].lower()
        if ext in ignore_exts or "manifest" in file:
            continue
        filepath = os.path.join(root, file)
        relpath = os.path.relpath(filepath, base_dir)
        try:
            with open(filepath, "r", encoding="utf-8", errors="ignore") as f:
                for line_num, line in enumerate(f, 1):
                    if pattern.search(line):
                        results.append((relpath, line_num, line.strip()))
        except Exception as e:
            pass

print(f"Total matches found: {len(results)}")
file_counts = {}
for r in results:
    file_counts[r[0]] = file_counts.get(r[0], 0) + 1

for f, count in sorted(file_counts.items(), key=lambda x: x[1], reverse=True):
    print(f"{f}: {count} matches")

with open(os.path.join(base_dir, r"Docs\Verification\temp\search_results.txt"), "w", encoding="utf-8") as out:
    for r in results:
        out.write(f"{r[0]}:{r[1]}: {r[2]}\n")

print("Saved detailed results to Docs\\Verification\\temp\\search_results.txt")
