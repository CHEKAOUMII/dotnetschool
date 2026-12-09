import json
from contextlib import closing
from http import HTTPStatus
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from os import environ

import psycopg2


STATUSES = {"pending", "in_progress", "completed"}


def open_database():
    return psycopg2.connect(
        host="127.0.0.1",
        dbname="school_app_prototype",
        user="pencil2_prototype",
        passfile=environ["PGPASSFILE"],
        connect_timeout=3,
        options="-c statement_timeout=3000",
    )


def initialize():
    with closing(open_database()) as connection, connection, connection.cursor() as cursor:
        cursor.execute("""
            CREATE TABLE IF NOT EXISTS synthetic_social_record (
                id integer PRIMARY KEY CHECK (id = 1),
                status text NOT NULL CHECK (status IN ('pending', 'in_progress', 'completed')),
                version bigint NOT NULL CHECK (version > 0)
            )
            """)
        cursor.execute("INSERT INTO synthetic_social_record VALUES (1, 'pending', 1) ON CONFLICT DO NOTHING")


def student_record(update=None):
    with closing(open_database()) as connection, connection, connection.cursor() as cursor:
        if update is None:
            cursor.execute("SELECT status, version FROM synthetic_social_record WHERE id = 1")
        else:
            cursor.execute("""
                UPDATE synthetic_social_record
                SET status = %s, version = version + 1
                WHERE id = 1 AND version = %s
                RETURNING status, version
                """, update)
        row = cursor.fetchone()
        return {"status": row[0], "version": row[1]} if row else None


class PrototypeHandler(BaseHTTPRequestHandler):
    def respond(self, status, data):
        body = json.dumps(data).encode("utf-8")
        self.send_response(status)
        self.send_header("Content-Type", "application/json; charset=utf-8")
        self.send_header("Content-Length", str(len(body)))
        self.send_header("Cache-Control", "no-store")
        self.end_headers()
        self.wfile.write(body)

    def do_GET(self):
        if self.path != "/student":
            self.respond(HTTPStatus.NOT_FOUND, {"error": "not_found"})
            return
        self.fetch_or_update()

    def do_PUT(self):
        if self.path != "/student":
            self.respond(HTTPStatus.NOT_FOUND, {"error": "not_found"})
            return
        try:
            length = int(self.headers.get("Content-Length", "0"))
            if self.headers.get_content_type() != "application/json" or not 0 < length <= 512:
                raise ValueError
            data = json.loads(self.rfile.read(length))
            status, version = data["status"], data["version"]
            if not isinstance(status, str) or status not in STATUSES:
                raise ValueError
            if type(version) is not int or not 0 < version <= 2**63 - 1:
                raise ValueError
        except (ValueError, KeyError, TypeError):
            self.respond(HTTPStatus.BAD_REQUEST, {"error": "invalid_record"})
            return
        self.fetch_or_update((status, version))

    def fetch_or_update(self, update=None):
        try:
            record = student_record(update)
        except psycopg2.Error:
            self.log_error("Prototype database operation failed")
            self.respond(HTTPStatus.SERVICE_UNAVAILABLE, {"error": "database_unavailable"})
            return
        if record is not None:
            self.respond(HTTPStatus.OK, record)
        elif update is None:
            self.respond(HTTPStatus.NOT_FOUND, {"error": "record_missing"})
        else:
            self.respond(HTTPStatus.CONFLICT, {"error": "version_conflict"})


if __name__ == "__main__":
    initialize()
    with ThreadingHTTPServer(("127.0.0.1", 9081), PrototypeHandler) as server:
        server.serve_forever()
