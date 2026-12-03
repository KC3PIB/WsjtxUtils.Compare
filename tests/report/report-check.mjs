import assert from "node:assert/strict";
import { mkdtemp, readFile, rm, copyFile } from "node:fs/promises";
import { tmpdir } from "node:os";
import { dirname, join, resolve } from "node:path";
import { fileURLToPath, pathToFileURL } from "node:url";
import { execFileSync } from "node:child_process";
import { chromium } from "playwright";

const here = dirname(fileURLToPath(import.meta.url));
const session = await mkdtemp(join(tmpdir(), "wsjtx-report-check-"));
try {
    const app =
        process.env.WSJTX_COMPARE_DLL ??
        resolve(
            here,
            "../../src/WsjtxUtils.Compare.Console/bin/Release/net10.0/WsjtxUtils.Compare.Console.dll",
        );
    await copyFile(join(here, "fixture.jsonl"), join(session, "observations.jsonl"));
    execFileSync(process.env.DOTNET_EXE ?? "dotnet", [app, "report", session], { stdio: "inherit" });
    execFileSync(
        process.env.PYTHON_EXE ?? "python3",
        [join(here, "check-export.py"), session, "--expected-pairs", "2"],
        { stdio: "inherit" },
    );

    const browser = await chromium.launch();
    try {
        const page = await browser.newPage({
            offline: true,
            acceptDownloads: true,
            viewport: { width: 360, height: 900 },
        });
        const errors = [];
        page.on("pageerror", (error) => errors.push(error.message));
        await page.goto(pathToFileURL(join(session, "report.html")).href);
        await page.getByRole("heading", { name: "Reception diagnostics" }).waitFor();
        assert.equal(await page.locator("#series-both").innerText(), "3");
        assert.equal(await page.locator("#series-delta").innerText(), "+2 dB");

        const until = page.locator("#range-end");
        await until.selectOption({ index: 1 });
        await page.getByRole("button", { name: "Apply range" }).click();
        assert.equal(await page.locator("#series-both").innerText(), "1");
        assert.equal(await page.locator("#series-delta").innerText(), "+3 dB");
        await page.getByRole("button", { name: "Reset range" }).click();

        await page.getByLabel("Find a callsign").fill("W1AW");
        assert.equal(await page.locator("#station-list tbody tr").count(), 1);
        await page.getByLabel("Decode outcome").selectOption("onlyB");
        assert.equal(await page.locator("#station-list tbody tr").count(), 0);

        const [download] = await Promise.all([
            page.waitForEvent("download"),
            page.getByRole("link", { name: "Download analysis CSV" }).click(),
        ]);
        assert.equal(download.suggestedFilename(), "receptions-v1.csv");
        assert.deepEqual(
            await readFile(await download.path()),
            await readFile(join(session, "receptions-v1.csv")),
        );
        assert.equal(await page.evaluate(() => document.documentElement.scrollWidth), 360);
        assert.deepEqual(errors, []);
    } finally {
        await browser.close();
    }
} finally {
    await rm(session, { recursive: true, force: true });
}
