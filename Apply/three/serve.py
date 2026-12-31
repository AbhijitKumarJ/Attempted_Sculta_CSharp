#!/usr/bin/env python3
"""Minimal local static server with MIME types required for browser-wasm AOT."""
import http.server
import mimetypes
import os
import socketserver

ROOT = os.path.dirname(os.path.abspath(__file__))
PORT = 8780

mimetypes.add_type("application/wasm", ".wasm")
mimetypes.add_type("text/javascript", ".mjs")
mimetypes.add_type("text/javascript", ".js")
mimetypes.add_type("application/json", ".json")


class Handler(http.server.SimpleHTTPRequestHandler):
    def __init__(self, *args, **kwargs):
        super().__init__(*args, directory=ROOT, **kwargs)


class ReusableTCPServer(socketserver.TCPServer):
    allow_reuse_address = True


if __name__ == "__main__":
    with ReusableTCPServer(("127.0.0.1", PORT), Handler) as httpd:
        print(f"Serving Sculta.Wasm sample at http://127.0.0.1:{PORT}/", flush=True)
        httpd.serve_forever()
