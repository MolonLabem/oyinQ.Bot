"""Compare independent VSTest discovery with this build's PostgreSQL results."""
from collections import Counter
from pathlib import Path
import sys
import xml.etree.ElementTree as ET

if len(sys.argv) != 3:
    sys.exit("Usage: verify-postgres-tests.py DISCOVERY.txt RESULTS.trx")
discovery, trx = map(Path, sys.argv[1:])
if trx.stat().st_mtime_ns < discovery.stat().st_mtime_ns:
    sys.exit("Stale TRX report predates test discovery.")

# A filtered run omits both the missing results and their TestDefinitions.
suite = "oyinQ.Bot.Tests.PostgreSqlStabilizationTests"
required = Counter(name for line in discovery.read_text(encoding="utf-8-sig").splitlines()
                   if (name := line.strip()).startswith(suite + "."))
if not required:
    sys.exit("No PostgreSQL integrity tests were discovered.")

report = ET.parse(trx)
ns = {"t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}
if report.find("t:ResultSummary", ns).attrib["outcome"] != "Completed":
    sys.exit("The test run did not complete successfully.")
definitions = {
    test.attrib["id"]: test.attrib["name"]
    for test in report.findall("t:TestDefinitions/t:UnitTest", ns)
    if test.find("t:TestMethod", ns).attrib["className"] == suite
}
observed = Counter()
for result in report.findall("t:Results/t:UnitTestResult", ns):
    name = result.attrib["testName"]
    test_id = result.attrib["testId"]
    if test_id in definitions or name.startswith(suite + "."):
        if definitions.get(test_id) != name:
            sys.exit(f"Result does not match the test definition: {name}")
        if result.attrib["outcome"] != "Passed":
            sys.exit(f"{name}: {result.attrib['outcome']}")
        observed[name] += 1
if observed != required:
    missing = list((required - observed).elements())
    extra = list((observed - required).elements())
    sys.exit(f"PostgreSQL result mismatch. Missing: {missing}. Unexpected: {extra}.")
print(f"Verified {sum(required.values())} PostgreSQL integrity tests passed.")
