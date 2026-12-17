"""Zero-dependency Excel (.xlsx / XML .xls) and CSV parser + XLSX writer for ExamFlow."""

import csv
import io
import re
import xml.etree.ElementTree as ET
import zipfile
from xml.sax.saxutils import escape

REQUIRED_COLUMNS = ["Roll_No", "Student_Name", "Branch", "Semester", "Subject_Code"]

_HEADER_ALIASES = {
    "rollno": "Roll_No",
    "roll_no": "Roll_No",
    "rollnumber": "Roll_No",
    "studentid": "Roll_No",
    "id": "Roll_No",
    "studentname": "Student_Name",
    "student_name": "Student_Name",
    "name": "Student_Name",
    "branch": "Branch",
    "department": "Branch",
    "semester": "Semester",
    "sem": "Semester",
    "subjectcode": "Subject_Code",
    "subject_code": "Subject_Code",
    "subject": "Subject_Code",
}


def _norm_header(raw):
    key = re.sub(r"[^a-z0-9_]", "", str(raw or "").strip().lower())
    return _HEADER_ALIASES.get(key) or _HEADER_ALIASES.get(key.replace("_", ""))


def _col_letters_to_index(ref):
    letters = "".join(ch for ch in ref if ch.isalpha()).upper()
    idx = 0
    for ch in letters:
        idx = idx * 26 + (ord(ch) - ord("A") + 1)
    return max(0, idx - 1)


def _index_to_col_letters(idx):
    n = idx + 1
    out = []
    while n > 0:
        n, rem = divmod(n - 1, 26)
        out.append(chr(65 + rem))
    return "".join(reversed(out))


def _read_xlsx_rows(raw_bytes):
    with zipfile.ZipFile(io.BytesIO(raw_bytes), "r") as zf:
        shared_strings = []
        if "xl/sharedStrings.xml" in zf.namelist():
            root = ET.fromstring(zf.read("xl/sharedStrings.xml"))
            for si in root.iter():
                if si.tag.endswith("}si") or si.tag == "si":
                    parts = [t.text or "" for t in si.iter() if t.tag.endswith("}t") or t.tag == "t"]
                    shared_strings.append("".join(parts))

        sheet_paths = sorted(
            name for name in zf.namelist()
            if name.startswith("xl/worksheets/sheet") and name.endswith(".xml")
        )
        if not sheet_paths:
            raise ValueError("No worksheet found inside .xlsx file.")

        sheet_root = ET.fromstring(zf.read(sheet_paths[0]))
        rows = []
        for row_el in sheet_root.iter():
            if not (row_el.tag.endswith("}row") or row_el.tag == "row"):
                continue
            row_vals = {}
            max_col = -1
            for c_el in row_el:
                if not (c_el.tag.endswith("}c") or c_el.tag == "c"):
                    continue
                ref = c_el.attrib.get("r", "")
                col_idx = _col_letters_to_index(ref) if ref else (max_col + 1)
                max_col = max(max_col, col_idx)
                cell_type = c_el.attrib.get("t", "")

                val = ""
                if cell_type == "inlineStr":
                    val = "".join(t.text or "" for t in c_el.iter() if t.tag.endswith("}t") or t.tag == "t")
                else:
                    v_el = next((ch for ch in c_el if ch.tag.endswith("}v") or ch.tag == "v"), None)
                    if v_el is not None and v_el.text is not None:
                        if cell_type == "s":
                            s_idx = int(v_el.text)
                            val = shared_strings[s_idx] if 0 <= s_idx < len(shared_strings) else ""
                        else:
                            val = v_el.text
                row_vals[col_idx] = str(val).strip()

            if max_col >= 0:
                row_list = [row_vals.get(i, "") for i in range(max_col + 1)]
                if any(cell != "" for cell in row_list):
                    rows.append(row_list)
        return rows


def _read_xml_xls_rows(raw_bytes):
    root = ET.fromstring(raw_bytes.decode("utf-8", errors="replace"))
    rows = []
    for row_el in root.iter():
        if not (row_el.tag.endswith("}Row") or row_el.tag == "Row"):
            continue
        vals = []
        for cell_el in row_el:
            if not (cell_el.tag.endswith("}Cell") or cell_el.tag == "Cell"):
                continue
            data_el = next((ch for ch in cell_el if ch.tag.endswith("}Data") or ch.tag == "Data"), None)
            vals.append((data_el.text or "").strip() if data_el is not None else "")
        if any(v != "" for v in vals):
            rows.append(vals)
    return rows


def parse_and_validate_students(filename, raw_bytes):
    """Parse .xlsx, XML .xls, or .csv bytes and validate columns & duplicate Roll_Nos."""
    lower = (filename or "").lower()
    if raw_bytes[:2] == b"PK" or lower.endswith(".xlsx"):
        try:
            rows = _read_xlsx_rows(raw_bytes)
        except zipfile.BadZipFile:
            raise ValueError("Invalid .xlsx file: unable to open spreadsheet archive.")
    elif raw_bytes[:8] == b"\xd0\xcf\x11\xe0\xa1\xb1\x1a\xe1":
        raise ValueError("Legacy binary .xls format is not supported directly. Please save as .xlsx or .csv.")
    elif raw_bytes.lstrip().startswith(b"<?xml") or b"<Workbook" in raw_bytes[:512]:
        rows = _read_xml_xls_rows(raw_bytes)
    else:
        text = raw_bytes.decode("utf-8-sig", errors="replace")
        rows = [[c.strip() for c in r] for r in csv.reader(io.StringIO(text)) if any(c.strip() for c in r)]

    if not rows:
        raise ValueError("Uploaded file is empty.")

    header_row = rows[0]
    col_map = {}
    for idx, h in enumerate(header_row):
        canon = _norm_header(h)
        if canon and canon not in col_map:
            col_map[canon] = idx

    missing = [col for col in REQUIRED_COLUMNS if col not in col_map]
    if missing:
        raise ValueError(
            f"Missing required column(s): {', '.join(missing)}. "
            f"Expected columns: {', '.join(REQUIRED_COLUMNS)}."
        )

    students = []
    seen_rolls = {}
    duplicates = []
    incomplete_rows = []

    for row_num, row in enumerate(rows[1:], start=2):
        def get_val(col_name):
            idx = col_map[col_name]
            return row[idx].strip() if idx < len(row) else ""

        roll_no = get_val("Roll_No")
        name = get_val("Student_Name")
        branch = get_val("Branch").upper()
        semester = get_val("Semester")
        subject_code = get_val("Subject_Code").upper()

        if not any([roll_no, name, branch, semester, subject_code]):
            continue
        if not roll_no or not name or not branch or not semester or not subject_code:
            incomplete_rows.append(str(row_num))
            continue

        key = roll_no.upper()
        if key in seen_rolls:
            duplicates.append(f"{roll_no} (rows {seen_rolls[key]} & {row_num})")
        else:
            seen_rolls[key] = row_num
            students.append(
                {
                    "id": roll_no,
                    "name": name,
                    "branch": branch,
                    "semester": semester,
                    "subject_code": subject_code,
                }
            )

    if duplicates:
        sample = ", ".join(duplicates[:5])
        suffix = f" and {len(duplicates) - 5} more" if len(duplicates) > 5 else ""
        raise ValueError(f"Duplicate Roll_No entries detected: {sample}{suffix}.")

    if incomplete_rows:
        raise ValueError(f"Incomplete student data on row(s): {', '.join(incomplete_rows[:5])}. All 5 columns are required.")

    if not students:
        raise ValueError("No valid student rows found below the header.")

    return students


def build_xlsx_bytes(sheet_title, headers, rows):
    """Build a valid OpenXML .xlsx workbook in memory."""
    safe_title = re.sub(r"[\\/*?:\[\]]", "_", sheet_title or "Sheet1")[:31] or "Sheet1"
    all_rows = [list(headers)] + [list(r) for r in rows]

    shared = []
    shared_map = {}

    def intern(val):
        s = str(val if val is not None else "")
        if s not in shared_map:
            shared_map[s] = len(shared)
            shared.append(s)
        return shared_map[s]

    sheet_rows_xml = []
    for r_idx, row in enumerate(all_rows, start=1):
        cells_xml = []
        style_attr = ' s="1"' if r_idx == 1 else ""
        for c_idx, val in enumerate(row):
            ref = f"{_index_to_col_letters(c_idx)}{r_idx}"
            s_id = intern(val)
            cells_xml.append(f'<c r="{ref}" t="s"{style_attr}><v>{s_id}</v></c>')
        sheet_rows_xml.append(f'<row r="{r_idx}">{"".join(cells_xml)}</row>')

    si_xml = "".join(f'<si><t xml:space="preserve">{escape(s)}</t></si>' for s in shared)
    shared_xml = (
        '<?xml version="1.0" encoding="UTF-8" standalone="yes"?>'
        f'<sst xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" count="{len(shared)}" uniqueCount="{len(shared)}">'
        f"{si_xml}</sst>"
    )

    sheet_xml = (
        '<?xml version="1.0" encoding="UTF-8" standalone="yes"?>'
        '<worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">'
        '<sheetData>'
        f'{"".join(sheet_rows_xml)}'
        '</sheetData></worksheet>'
    )

    styles_xml = (
        '<?xml version="1.0" encoding="UTF-8" standalone="yes"?>'
        '<styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">'
        '<fonts count="2"><font><sz val="11"/><name val="Calibri"/></font><font><b/><sz val="11"/><color rgb="FFFFFFFF"/><name val="Calibri"/></font></fonts>'
        '<fills count="3"><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill><fill><patternFill patternType="solid"><fgColor rgb="FF1D4ED8"/></patternFill></fill></fills>'
        '<borders count="1"><border><left/><right/><top/><bottom/><diagonal/></border></borders>'
        '<cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs>'
        '<cellXfs count="2"><xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0"/><xf numFmtId="0" fontId="1" fillId="2" borderId="0" xfId="0" applyFont="1" applyFill="1"/></cellXfs>'
        '</styleSheet>'
    )

    workbook_xml = (
        '<?xml version="1.0" encoding="UTF-8" standalone="yes"?>'
        '<workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" '
        'xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">'
        f'<sheets><sheet name="{escape(safe_title)}" sheetId="1" r:id="rId1"/></sheets>'
        '</workbook>'
    )

    wb_rels_xml = (
        '<?xml version="1.0" encoding="UTF-8" standalone="yes"?>'
        '<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">'
        '<Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/>'
        '<Relationship Id="rId2" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/sharedStrings" Target="sharedStrings.xml"/>'
        '<Relationship Id="rId3" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles" Target="styles.xml"/>'
        '</Relationships>'
    )

    root_rels_xml = (
        '<?xml version="1.0" encoding="UTF-8" standalone="yes"?>'
        '<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">'
        '<Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/>'
        '</Relationships>'
    )

    content_types_xml = (
        '<?xml version="1.0" encoding="UTF-8" standalone="yes"?>'
        '<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">'
        '<Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>'
        '<Default Extension="xml" ContentType="application/xml"/>'
        '<Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>'
        '<Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>'
        '<Override PartName="/xl/sharedStrings.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sharedStrings+xml"/>'
        '<Override PartName="/xl/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/>'
        '</Types>'
    )

    buf = io.BytesIO()
    with zipfile.ZipFile(buf, "w", compression=zipfile.ZIP_DEFLATED) as zf:
        zf.writestr("[Content_Types].xml", content_types_xml)
        zf.writestr("_rels/.rels", root_rels_xml)
        zf.writestr("xl/workbook.xml", workbook_xml)
        zf.writestr("xl/_rels/workbook.xml.rels", wb_rels_xml)
        zf.writestr("xl/styles.xml", styles_xml)
        zf.writestr("xl/sharedStrings.xml", shared_xml)
        zf.writestr("xl/worksheets/sheet1.xml", sheet_xml)
    return buf.getvalue()
