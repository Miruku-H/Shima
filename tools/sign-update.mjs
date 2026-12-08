#!/usr/bin/env node
/**
 * Ed25519 manifest signing & verification helper for Shima updates.
 *
 * Usage:
 *   node tools/sign-update.mjs --sign --in site/update.json --out site/update.json.sig --key <private.pem>
 *   node tools/sign-update.mjs --verify --in site/update.json --sig site/update.json.sig
 */
import crypto from "node:crypto";
import fs from "node:fs";
import path from "node:path";

const PINNED_PUBLIC_KEY_BASE64 = "gVTPSxs0rZ3O7O6Sgm/Yhbt8OfxGWWbg9O/Y7Qh0kdg=";
const PINNED_PUBLIC_KEY_HEX = "8154cf4b1b34ad9dceecee92826fd885bb7c39fc465966e0f4efd8ed087491d8";
const PINNED_PUBLIC_KEY_SHA256 = "7446eb68be9c4c048e0604e244bdfbe23c5e622b92e4518195f1192eac2c8bc5";
const ED25519_SPKI_PREFIX = Buffer.from("302a300506032b6570032100", "hex");

function getPinnedPublicKey() {
  const rawPub = Buffer.from(PINNED_PUBLIC_KEY_BASE64, "base64");
  if (rawPub.length !== 32) {
    throw new Error("Internal error: pinned public key length is not 32 bytes.");
  }
  if (rawPub.toString("hex") !== PINNED_PUBLIC_KEY_HEX) {
    throw new Error("Internal error: pinned public key hex mismatch.");
  }
  const spkiDer = Buffer.concat([ED25519_SPKI_PREFIX, rawPub]);
  const fp = crypto.createHash("sha256").update(spkiDer).digest("hex");
  if (fp !== PINNED_PUBLIC_KEY_SHA256) {
    throw new Error("Internal error: pinned public key SPKI SHA-256 fingerprint mismatch.");
  }
  return crypto.createPublicKey({ key: spkiDer, format: "der", type: "spki" });
}

function parseArgs(argv) {
  let mode = null;
  let inPath = null;
  let outPath = null;
  let sigPath = null;
  let keyPath = null;

  for (let i = 0; i < argv.length; i++) {
    const arg = argv[i];
    if (arg === "--sign") {
      if (mode && mode !== "sign") throw new Error("Cannot specify both --sign and --verify.");
      mode = "sign";
    } else if (arg === "--verify") {
      if (mode && mode !== "verify") throw new Error("Cannot specify both --sign and --verify.");
      mode = "verify";
    } else if (arg === "--in") {
      inPath = argv[++i] ?? null;
      if (!inPath) throw new Error("Missing value for --in.");
    } else if (arg === "--out") {
      outPath = argv[++i] ?? null;
      if (!outPath) throw new Error("Missing value for --out.");
    } else if (arg === "--sig") {
      sigPath = argv[++i] ?? null;
      if (!sigPath) throw new Error("Missing value for --sig.");
    } else if (arg === "--key") {
      keyPath = argv[++i] ?? null;
      if (!keyPath) throw new Error("Missing value for --key.");
    } else if (arg === "-h" || arg === "--help") {
      return { mode: "help" };
    } else {
      throw new Error(`Unknown argument: ${arg}`);
    }
  }

  if (!mode) {
    throw new Error("Must specify either --sign or --verify.");
  }
  if (!inPath) {
    throw new Error("Missing required --in <file>.");
  }
  if (mode === "sign") {
    if (!outPath) throw new Error("Missing required --out <sigFile> for --sign.");
    if (!keyPath) throw new Error("Missing required --key <private.pem> for --sign.");
  } else if (mode === "verify") {
    if (!sigPath) throw new Error("Missing required --sig <sigFile> for --verify.");
  }

  return { mode, inPath, outPath, sigPath, keyPath };
}

function printUsage() {
  console.log(
    "Usage:\n" +
      "  node tools/sign-update.mjs --sign --in <update.json> --out <update.json.sig> --key <private.pem>\n" +
      "  node tools/sign-update.mjs --verify --in <update.json> --sig <update.json.sig>"
  );
}

function main() {
  let opts;
  try {
    opts = parseArgs(process.argv.slice(2));
  } catch (err) {
    console.error(`[sign-update] Error: ${err instanceof Error ? err.message : String(err)}`);
    printUsage();
    process.exit(2);
  }

  if (opts.mode === "help") {
    printUsage();
    process.exit(0);
  }

  const pinnedPubKey = getPinnedPublicKey();
  const inResolved = path.resolve(opts.inPath);
  if (!fs.existsSync(inResolved)) {
    console.error(`[sign-update] Input file not found: ${inResolved}`);
    process.exit(1);
  }
  const payload = fs.readFileSync(inResolved);

  if (opts.mode === "sign") {
    const keyResolved = path.resolve(opts.keyPath);
    const outResolved = path.resolve(opts.outPath);
    if (!fs.existsSync(keyResolved)) {
      console.error(`[sign-update] Key file not found: ${keyResolved}`);
      process.exit(1);
    }

    let privKey;
    try {
      const pemText = fs.readFileSync(keyResolved, "utf8");
      privKey = crypto.createPrivateKey({ key: pemText, format: "pem" });
    } catch {
      console.error("[sign-update] Failed to load Ed25519 private key from PEM file.");
      process.exit(1);
    }

    if (privKey.asymmetricKeyType !== "ed25519") {
      console.error(`[sign-update] Expected ed25519 private key, got: ${privKey.asymmetricKeyType ?? "unknown"}`);
      process.exit(1);
    }

    const derivedPubDer = crypto.createPublicKey(privKey).export({ format: "der", type: "spki" });
    if (
      derivedPubDer.length !== ED25519_SPKI_PREFIX.length + 32 ||
      !derivedPubDer.subarray(0, ED25519_SPKI_PREFIX.length).equals(ED25519_SPKI_PREFIX)
    ) {
      console.error("[sign-update] Derived public key is not valid Ed25519 SPKI.");
      process.exit(1);
    }
    const derivedRawPub = derivedPubDer.subarray(ED25519_SPKI_PREFIX.length);
    if (derivedRawPub.toString("base64") !== PINNED_PUBLIC_KEY_BASE64) {
      console.error("[sign-update] Private key does not match the pinned Shima manifest public key.");
      process.exit(1);
    }

    const signature = crypto.sign(null, payload, privKey);
    if (signature.length !== 64) {
      console.error(`[sign-update] Unexpected Ed25519 signature length: ${signature.length}`);
      process.exit(1);
    }

    if (!crypto.verify(null, payload, pinnedPubKey, signature)) {
      console.error("[sign-update] Self-verification against pinned public key failed.");
      process.exit(1);
    }

    const outDir = path.dirname(outResolved);
    fs.mkdirSync(outDir, { recursive: true });
    fs.writeFileSync(outResolved, signature);

    const payloadHash = crypto.createHash("sha256").update(payload).digest("hex");
    console.log(
      `[sign-update] Signed OK: in=${opts.inPath} (${payload.length} bytes, sha256=${payloadHash}) -> out=${opts.outPath} (64 bytes)`
    );
    process.exit(0);
  }

  // --verify
  const sigResolved = path.resolve(opts.sigPath);
  if (!fs.existsSync(sigResolved)) {
    console.error(`[sign-update] Signature file not found: ${sigResolved}`);
    process.exit(1);
  }
  const sig = fs.readFileSync(sigResolved);
  if (sig.length !== 64) {
    console.error(`[sign-update] Verification FAILED: signature length is ${sig.length} bytes (expected 64).`);
    process.exit(1);
  }

  const ok = crypto.verify(null, payload, pinnedPubKey, sig);
  if (!ok) {
    console.error("[sign-update] Verification FAILED: Ed25519 signature mismatch.");
    process.exit(1);
  }

  const payloadHash = crypto.createHash("sha256").update(payload).digest("hex");
  console.log(
    `[sign-update] Verified OK: in=${opts.inPath} (${payload.length} bytes, sha256=${payloadHash}) sig=${opts.sigPath} (64 bytes)`
  );
  process.exit(0);
}

main();
