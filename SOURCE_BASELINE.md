# Source baseline

- Crest tag: `4.23.0`.
- Commit: `db0658ff0b2e93e4a9e28cc2867509658b0ecc00`.
- Origin: https://github.com/wave-harmonic/crest.git
- Initial untouched import: local commit `dff5e8d`.
- Imported `Assets/Crest` and its meta file without deliberate modification.
- Initial scaffold: installed official `com.unity.template.urp-blank-17.2.1.tgz` from Unity 6000.6.5f1; resolved target packages are pinned in Packages.

The original request named Unity 6.3. The user subsequently selected **6000.6.5f1**, now the required target with URP 17.6.0. This historical baseline is not a statement of functional acceptance. Current source preservation evidence is in TEST_RESULTS.md and Evidence/guid-compute-preservation.json.

P14.2 adapts the first write pass in `FFTSpectrum.compute` for Intel DX12. The frequency mask and spectrum equations retain their original meaning. The GUID audit reports the exact recorded shader change. The strict source comparison continues to report the byte difference.
