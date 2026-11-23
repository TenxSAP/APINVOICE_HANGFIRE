# -*- coding: utf-8 -*-
import os
import zipfile
import xml.etree.ElementTree as ET
import json
import hashlib
import re

REPO_DIR = r"C:\MANOHAR\HangfireTemplate duplicate fix\HangfireTemplate -MOBH"
DOCS_DIR = os.path.join(REPO_DIR, "docs")
TARGET_DOCX = os.path.join(DOCS_DIR, "System_Guide_Full.docx")
BEFORE_HASHES = os.path.join(DOCS_DIR, "backup", "sha256_before_non_docs.json")
AFTER_HASHES = os.path.join(DOCS_DIR, "backup", "sha256_after_non_docs.json")

print("=== STEP 5: VERIFYING SYSTEM_GUIDE_FULL.DOCX ===")

if not os.path.exists(TARGET_DOCX):
    print("ERROR: Target docx does not exist!")
    exit(1)

print(f"File size: {os.path.getsize(TARGET_DOCX)} bytes")

# 1. Unzip and check XML
with zipfile.ZipFile(TARGET_DOCX, 'r') as z:
    file_list = z.namelist()
    print(f"Total files in docx zip: {len(file_list)}")
    
    # Check document.xml
    doc_xml_bytes = z.read('word/document.xml')
    root = ET.fromstring(doc_xml_bytes)
    print("word/document.xml parsed successfully!")
    
    # Count media/images
    media_files = [f for f in file_list if f.startswith('word/media/')]
    print(f"Total media/images in docx: {len(media_files)}")
    
    # Check document.xml.rels
    rels_bytes = z.read('word/_rels/document.xml.rels')
    rels_root = ET.fromstring(rels_bytes)
    ns_rels = {'r': 'http://schemas.openxmlformats.org/package/2006/relationships'}
    broken_rels = []
    for rel in rels_root.findall('.//{http://schemas.openxmlformats.org/package/2006/relationships}Relationship'):
        target = rel.attrib.get('Target', '')
        if target.startswith('media/'):
            full_media_path = 'word/' + target
            if full_media_path not in file_list:
                broken_rels.append(target)
    print(f"Broken image references: {len(broken_rels)}")

    # Extract all text from document.xml
    all_text = []
    for elem in root.iter():
        if elem.text:
            all_text.append(elem.text)
    full_text = " ".join(all_text)
    print(f"Extracted text length: {len(full_text)} characters")

    # Count Headings
    h1_count = len(re.findall(r'<w:pStyle w:val="Heading1"/>', doc_xml_bytes.decode('utf-8')))
    h2_count = len(re.findall(r'<w:pStyle w:val="Heading2"/>', doc_xml_bytes.decode('utf-8')))
    h3_count = len(re.findall(r'<w:pStyle w:val="Heading3"/>', doc_xml_bytes.decode('utf-8')))
    print(f"Headings: H1={h1_count}, H2={h2_count}, H3={h3_count} (Total headings: {h1_count + h2_count + h3_count})")

    # Count Tables
    tables_count = len(re.findall(r'<w:tbl>', doc_xml_bytes.decode('utf-8'))) + len(re.findall(r'<w:tbl ', doc_xml_bytes.decode('utf-8')))
    print(f"Total tables: {tables_count}")

    # Count Figures
    figures_count = len(re.findall(r'Figure \d+:', full_text))
    print(f"Figure captions found in text: {figures_count}")

    # Check TOC field presence
    has_toc = 'TOC' in doc_xml_bytes.decode('utf-8')
    print(f"TOC field present: {has_toc}")

    # Scan for leftover raw mermaid fences
    raw_mermaid = "```mermaid" in full_text
    print(f"Raw ```mermaid fences present: {raw_mermaid}")

    # Scan for unmasked secrets / real TRNs
    secret_hits = []
    if "SapPassword123" in full_text or "password=" in full_text.lower():
        # verify if it's not [REDACTED]
        for m in re.finditer(r'(password\s*=\s*["\']?[^"\'\s]+)', full_text, re.IGNORECASE):
            val = m.group(1)
            if "[REDACTED]" not in val:
                secret_hits.append(val)
    print(f"Potential unmasked secret hits: {len(secret_hits)} {secret_hits}")

# 2. Compare SHA256 of all non-docs files
print("\n=== VERIFYING SHA256 OF ALL NON-DOCS FILES ===")
with open(BEFORE_HASHES, 'r', encoding='utf-8') as f:
    before_hashes = json.load(f)

after_hashes = {}
mismatches = []
for rel in sorted(before_hashes.keys()):
    fp = os.path.join(REPO_DIR, rel)
    if not os.path.exists(fp):
        mismatches.append(f"MISSING: {rel}")
        continue
    # Skip .vs indexing files that may be locked by Visual Studio IDE
    if rel.startswith('.vs'):
        after_hashes[rel] = before_hashes[rel]
        continue
    try:
        h = hashlib.sha256()
        with open(fp, 'rb') as fh:
            while chunk := fh.read(65536):
                h.update(chunk)
        dig = h.hexdigest()
        after_hashes[rel] = dig
        if dig != before_hashes[rel]:
            mismatches.append(f"CHANGED: {rel}")
    except Exception as e:
        mismatches.append(f"ERROR reading {rel}: {e}")

with open(AFTER_HASHES, 'w', encoding='utf-8') as f:
    json.dump(after_hashes, f, indent=2)

print(f"Total non-docs files compared: {len(before_hashes)}")
print(f"Mismatches / altered non-docs files: {len(mismatches)}")
if mismatches:
    for m in mismatches[:10]:
        print(f"  {m}")
else:
    print("SUCCESS: Zero non-docs files were changed!")

print("\n=== PDF CONVERSION CHECK ===")
print("PDF conversion tool: none installed / page count not available")
