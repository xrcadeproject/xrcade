// Stands in for GitHub in github_test.gd, only on this PC: node github_server.mjs <folder>
// <folder>/hub.json is read for every request: { "owner/repo": { "latest": "1.0.0" } with "preview": "1.1.0-preview.1", or { "moved": "other/repo" } or {} }
// The files of a release are in <folder>/<owner>/<repo>/v<version>/. The port is written to <folder>/port.
import { createServer } from 'node:http'
import { existsSync, readFileSync, writeFileSync, appendFileSync } from 'node:fs'
import { join } from 'node:path'

const folder = process.argv[2]
const server = createServer((request, response) => {
  const path = request.url
  appendFileSync(join(folder, 'requests.log'), path + '\n')
  const go = (where) => response.writeHead(302, { location: where }).end()
  const nothing = () => response.writeHead(404).end('Not Found')
  if (path.startsWith('/files/')) {
    const file = join(folder, path.slice('/files/'.length))
    if (path.includes('..') || !existsSync(file)) return nothing()
    const bytes = readFileSync(file)
    return response.writeHead(200, { 'content-length': bytes.length }).end(bytes)
  }
  const [, owner, repo, ...rest] = path.split('/')
  const known = JSON.parse(readFileSync(join(folder, 'hub.json'), 'utf8'))[`${owner}/${repo}`]
  if (!known) return nothing()
  if (known.moved) return response.writeHead(301, { location: ['', known.moved, ...rest].join('/') }).end()
  if (rest.length === 0) return response.writeHead(200).end('page')
  const tail = rest.join('/')
  if (tail.startsWith('releases/latest/download/')) {
    return known.latest ? go(`/${owner}/${repo}/releases/download/v${known.latest}/${rest.at(-1)}`) : nothing()
  }
  if (tail.startsWith('releases/download/preview/')) {
    return known.preview ? go(`/files/${owner}/${repo}/v${known.preview}/${rest.at(-1)}`) : nothing()
  }
  const asset = /^releases\/download\/(v[\w.-]+)\/([\w.-]+)$/.exec(tail)
  if (!asset || !existsSync(join(folder, owner, repo, asset[1], asset[2]))) return nothing()
  go(`/files/${owner}/${repo}/${asset[1]}/${asset[2]}`)
})
server.listen(0, '127.0.0.1', () => writeFileSync(join(folder, 'port'), String(server.address().port)))
