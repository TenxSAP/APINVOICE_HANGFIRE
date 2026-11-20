import subprocess
res = subprocess.run(["wmic", "process", "where", "name='w3wp.exe'", "get", "ProcessId,CommandLine"], capture_output=True, text=True)
print(res.stdout)
