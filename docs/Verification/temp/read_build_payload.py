with open(r"C:\MANOHAR\HangfireTemplate duplicate fix\HangfireTemplate -MOBH\HangfireTemplate\Services\APINVOICE_SYNC.cs", "r", encoding="utf-8") as f:
    lines = f.readlines()

for i in range(2545, 2755):
    print(f"{i+1}: {lines[i]}", end="")
