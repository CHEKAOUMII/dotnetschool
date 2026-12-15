"""Independent external monitor for Pencil2.

Runs outside Pencil2.Server. It probes HTTPS liveness and readiness and reads
optional evidence files that were transferred privately. It does not use school
accounts or dashboard credentials.
"""
