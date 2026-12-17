"""Core seat allocation and conflict checking algorithms for ExamFlow.

Assigns students to rooms and seats without exceeding each room's Total_Capacity,
while preventing students with the same Branch or Subject_Code from sitting in
adjacent seats (left/right/front/back, and optionally diagonal) whenever counts allow.
"""

from collections import defaultdict, deque


def _seat_label(row_num, col_num):
    """Format a 1-based row and column into a readable seat label."""
    return f"R{row_num}-C{col_num}"


def filter_students_by_branch(students, schedule_branch):
    """Return students matching the schedule's branch ('All Branches' or comma-separated)."""
    if not schedule_branch:
        return list(students)
    raw = str(schedule_branch).strip()
    if not raw or raw.lower() in ("all", "all branches", "all branch"):
        return list(students)
    allowed = {b.strip().upper() for b in raw.split(",") if b.strip()}
    if not allowed or "ALL" in allowed or "ALL BRANCHES" in allowed:
        return list(students)
    return [s for s in students if str(s.get("branch", "")).strip().upper() in allowed]


def _hall_capacity(hall):
    cap = int(hall.get("total_capacity") or 0)
    if cap > 0:
        return cap
    return int(hall["rows"]) * int(hall["columns"])


def allocate_seats(students, halls, anti_cheating=True, avoid_diagonal=False):
    """Assign students into halls and return allocation result dictionary."""
    usable_halls = [h for h in halls if str(h.get("status", "available")).lower() != "maintenance"]
    total_capacity = sum(_hall_capacity(h) for h in usable_halls)

    if not students:
        return {
            "allocations": [],
            "unassigned": [],
            "warnings": ["No eligible students found for this exam branch."],
            "stats": {
                "total_students": 0,
                "total_capacity": total_capacity,
                "assigned": 0,
                "unassigned": 0,
                "adjacency_conflicts": 0,
                "halls_used": 0,
            },
        }

    if not usable_halls:
        return {
            "allocations": [],
            "unassigned": list(students),
            "warnings": ["No available exam halls selected or configured."],
            "stats": {
                "total_students": len(students),
                "total_capacity": 0,
                "assigned": 0,
                "unassigned": len(students),
                "adjacency_conflicts": 0,
                "halls_used": 0,
            },
        }

    sorted_halls = sorted(usable_halls, key=lambda h: str(h["room_number"]))

    # Group students by (Branch, Subject_Code) so interleaving prevents both same-branch and same-subject neighbors.
    group_map = defaultdict(list)
    for student in sorted(
        students,
        key=lambda s: (str(s.get("branch", "")).upper(), str(s.get("subject_code", "")).upper(), str(s["id"])),
    ):
        b_key = str(student.get("branch", "")).strip().upper()
        sub_key = str(student.get("subject_code", "")).strip().upper()
        group_map[(b_key, sub_key)].append(student)

    queues = {
        key: deque(group)
        for key, group in sorted(group_map.items(), key=lambda item: -len(item[1]))
    }

    allocations = []
    warnings = []
    adjacency_conflicts = 0
    halls_used = set()

    for hall in sorted_halls:
        cols = int(hall.get("benches_per_row") or hall.get("columns") or 5)
        cap = _hall_capacity(hall)
        rows = max(int(hall.get("rows") or 1), (cap + cols - 1) // cols)
        grid = [[None for _ in range(cols)] for _ in range(rows)]
        seated_in_hall = 0

        for r in range(rows):
            if seated_in_hall >= cap:
                break
            for c in range(cols):
                if seated_in_hall >= cap:
                    break
                available_keys = [k for k, q in queues.items() if q]
                if not available_keys:
                    break

                forbidden_branches = set()
                forbidden_subjects = set()
                if anti_cheating:
                    neighbors = []
                    if c > 0 and grid[r][c - 1] is not None:
                        neighbors.append(grid[r][c - 1])
                    if r > 0 and grid[r - 1][c] is not None:
                        neighbors.append(grid[r - 1][c])
                    if avoid_diagonal and r > 0:
                        if c > 0 and grid[r - 1][c - 1] is not None:
                            neighbors.append(grid[r - 1][c - 1])
                        if c + 1 < cols and grid[r - 1][c + 1] is not None:
                            neighbors.append(grid[r - 1][c + 1])
                    for nb in neighbors:
                        if nb[0]:
                            forbidden_branches.add(nb[0])
                        if nb[1]:
                            forbidden_subjects.add(nb[1])

                strict_valid = [
                    k for k in available_keys
                    if k[0] not in forbidden_branches and (not k[1] or k[1] not in forbidden_subjects)
                ]
                branch_valid = [k for k in available_keys if k[0] not in forbidden_branches]

                if strict_valid:
                    chosen_key = max(strict_valid, key=lambda k: len(queues[k]))
                elif branch_valid:
                    chosen_key = max(branch_valid, key=lambda k: len(queues[k]))
                    if anti_cheating:
                        adjacency_conflicts += 1
                else:
                    chosen_key = max(available_keys, key=lambda k: len(queues[k]))
                    if anti_cheating:
                        adjacency_conflicts += 1

                student = queues[chosen_key].popleft()
                grid[r][c] = chosen_key
                seated_in_hall += 1
                halls_used.add(hall["room_number"])

                allocations.append(
                    {
                        "student_id": student["id"],
                        "student_name": student["name"],
                        "branch": student["branch"],
                        "semester": student.get("semester", "1"),
                        "subject_code": student.get("subject_code", ""),
                        "hall_id": hall["id"],
                        "room_number": hall["room_number"],
                        "rows": rows,
                        "columns": cols,
                        "row_num": r + 1,
                        "col_num": c + 1,
                        "seat_label": _seat_label(r + 1, c + 1),
                    }
                )

    unassigned = []
    for q in queues.values():
        unassigned.extend(list(q))

    if unassigned:
        warnings.append(
            f"Capacity Exceeded: {len(unassigned)} student(s) could not be seated "
            f"(Total students: {len(students)}, Total room capacity: {total_capacity})."
        )
    if adjacency_conflicts > 0:
        warnings.append(
            f"{adjacency_conflicts} seat(s) had unavoidable same-branch or same-subject neighbors due to uneven group sizes."
        )

    return {
        "allocations": allocations,
        "unassigned": unassigned,
        "warnings": warnings,
        "stats": {
            "total_students": len(students),
            "total_capacity": total_capacity,
            "assigned": len(allocations),
            "unassigned": len(unassigned),
            "adjacency_conflicts": adjacency_conflicts,
            "halls_used": len(halls_used),
        },
    }


def analyze_conflicts(students, halls, schedules, allocations):
    """Run automatic conflict checks across schedules, halls, capacities, and allocations."""
    conflicts = []
    available_halls = [h for h in halls if str(h.get("status", "available")).lower() != "maintenance"]
    total_capacity = sum(_hall_capacity(h) for h in available_halls)

    for sc in schedules:
        eligible = filter_students_by_branch(students, sc.get("branch", "All Branches"))
        if len(eligible) > total_capacity:
            conflicts.append(
                {
                    "severity": "error",
                    "category": "Capacity Deficit",
                    "title": f"{sc['subject']} ({sc['exam_date']})",
                    "detail": f"{len(eligible)} eligible students exceed total available hall capacity ({total_capacity} seats).",
                }
            )

    by_slot = defaultdict(list)
    for sc in schedules:
        slot = f"{sc['exam_date']} {sc['exam_time']}".strip()
        by_slot[slot].append(sc)

    for slot, slot_schedules in by_slot.items():
        if len(slot_schedules) > 1:
            for i in range(len(slot_schedules)):
                for j in range(i + 1, len(slot_schedules)):
                    s1 = slot_schedules[i]
                    s2 = slot_schedules[j]
                    e1 = {st["id"] for st in filter_students_by_branch(students, s1.get("branch"))}
                    e2 = {st["id"] for st in filter_students_by_branch(students, s2.get("branch"))}
                    overlap = e1 & e2
                    if overlap:
                        conflicts.append(
                            {
                                "severity": "error",
                                "category": "Student Timetable Clash",
                                "title": f"{slot}: {s1['subject']} vs {s2['subject']}",
                                "detail": f"{len(overlap)} student(s) are scheduled for two exams at the exact same date & time.",
                            }
                        )

    alloc_by_schedule = defaultdict(list)
    for a in allocations:
        alloc_by_schedule[a["schedule_id"]].append(a)

    for slot, slot_schedules in by_slot.items():
        if len(slot_schedules) > 1:
            hall_usage = defaultdict(list)
            for sc in slot_schedules:
                used_rooms = {a["room_number"] for a in alloc_by_schedule.get(sc["id"], [])}
                for room in used_rooms:
                    hall_usage[room].append(sc["subject"])
            for room, subjects in hall_usage.items():
                if len(subjects) > 1:
                    conflicts.append(
                        {
                            "severity": "error",
                            "category": "Hall Double-Booking",
                            "title": f"{room} at {slot}",
                            "detail": f"Hall {room} is allocated simultaneously to: {', '.join(subjects)}.",
                        }
                    )

    for sc in schedules:
        eligible = filter_students_by_branch(students, sc.get("branch", "All Branches"))
        sc_allocs = alloc_by_schedule.get(sc["id"], [])
        if eligible and not sc_allocs:
            conflicts.append(
                {
                    "severity": "warning",
                    "category": "Pending Allocation",
                    "title": f"{sc['subject']} ({sc['exam_date']})",
                    "detail": f"Seating plan has not been generated yet for {len(eligible)} eligible student(s).",
                }
            )
        elif eligible and len(sc_allocs) < len(eligible):
            conflicts.append(
                {
                    "severity": "warning",
                    "category": "Unassigned Students",
                    "title": f"{sc['subject']} ({sc['exam_date']})",
                    "detail": f"{len(eligible) - len(sc_allocs)} of {len(eligible)} eligible student(s) do not have seats.",
                }
            )

    return conflicts
