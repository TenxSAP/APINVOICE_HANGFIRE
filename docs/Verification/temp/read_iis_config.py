import xml.etree.ElementTree as ET

config_path = r"C:\Windows\System32\inetsrv\config\applicationHost.config"
try:
    tree = ET.parse(config_path)
    root = tree.getroot()
    sites = root.findall(".//sites/site")
    for site in sites:
        print(f"Site: {site.attrib.get('name')} (id={site.attrib.get('id')})")
        for app in site.findall("application"):
            print(f"  App: {app.attrib.get('path')} (appPool={app.attrib.get('applicationPool')})")
            for vdir in app.findall("virtualDirectory"):
                print(f"    VDir: {vdir.attrib.get('path')} -> {vdir.attrib.get('physicalPath')}")
except Exception as e:
    print(f"Error reading applicationHost.config: {e}")
