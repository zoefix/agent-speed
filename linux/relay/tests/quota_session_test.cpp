#include <fcntl.h>
#include <gtest/gtest.h>
#include <unistd.h>

#include <chrono>
#include <map>
#include <thread>

#include "agentspeed/codex_homes.hpp"
#include "agentspeed/quota/codex_line.hpp"
#include "agentspeed/remote_protocol.hpp"
#include "fixture_support.hpp"
#include "net_stub.hpp"
#include "quota_accounts.hpp"
#include "quota_session.hpp"
#include "quota_vendor_support.hpp"

// REMOTE 11 in the relay's process: the QUOTAS 10 vendor fixtures through the relay's readers and its HTTPS client
// (a local TLS server answering for every vendor host), the local routes, and the rules that keep a disabled source,
// a switched-off network and an agent that does not run from asking anything. Every line must pass the app's decoder.
using namespace agentspeed;
using namespace agentspeed::relay;
using namespace relay_test;

namespace {

constexpr std::int64_t kNow = 1794338773000;
const std::string kHost = "8C0D6B0A-1111-4222-8333-444455556666";
const std::vector<std::string> kVendorHosts = {"api.kimi.com", "cloudcode-pa.googleapis.com", "api.factory.ai", "cli-chat-proxy.grok.com"};

const TestPki& pki() {
    static const TestPki made = makePki(kVendorHosts);
    return made;
}

json::Value vendorCase(const char* name) {
    static const fixtures::JsonFile file(fixtures::fixtureDir() / "quota-cases.json");
    return file.root()["vendors"][name];
}

std::string body(const char* name) { return fixtures::compactJson(vendorCase(name)["body"]); }

std::string requestLine(const std::string& request) { return request.substr(0, request.find("\r\n")); }

std::string headerOf(const std::string& request, const std::string& name) {
    const auto at = request.find("\r\n" + name + ": ");
    if (at == std::string::npos) return {};
    const auto start = at + name.size() + 4;
    return request.substr(start, request.find("\r\n", start) - start);
}

// Every header name of a request, in order.
std::vector<std::string> headerNames(const std::string& request) {
    std::vector<std::string> out;
    std::size_t pos = request.find("\r\n") + 2;
    while (pos < request.size()) {
        const auto end = request.find("\r\n", pos);
        if (end == pos) break;
        out.push_back(request.substr(pos, request.find(':', pos) - pos));
        pos = end + 2;
    }
    return out;
}

// Each vendor's fixture answer by its request line.
std::optional<std::string> vendorAnswer(const std::string& request) {
    const auto line = requestLine(request);
    if (line == "GET /coding/v1/usages HTTP/1.1") return answer(200, body("kimiCurrent"));
    if (line == "POST /v1internal:loadCodeAssist HTTP/1.1") return answer(200, body("geminiProject"));
    if (line == "POST /v1internal:retrieveUserQuota HTTP/1.1") return answer(200, body("gemini"));
    if (line == "GET /api/billing/limits HTTP/1.1") return answer(200, body("droid"));
    if (line == "GET /v1/billing?format=credits HTTP/1.1") return answer(200, body("grokApi"));
    return answer(404, "{}");
}

class FakeLocator final : public quota::AntigravityLocator {
public:
    std::vector<quota::AntigravityServer> list;
    std::vector<quota::AntigravityServer> servers() override { return list; }
};

// The host's environment: its home folder.
quota::Environment environmentOf(const quota2_test::TempHome& home) {
    return [path = home.path.string()](const std::string& name) -> std::optional<std::string> {
        if (name == "HOME") return path;
        return std::nullopt;
    };
}

class Rig {
public:
    quota2_test::TempHome home;
    std::set<SourceKind> running;
    std::shared_ptr<quota2_test::CountingFiles> files = std::make_shared<quota2_test::CountingFiles>();
    std::shared_ptr<FakeLocator> antigravity = std::make_shared<FakeLocator>();
    net::ClientOptions client;
    std::unique_ptr<QuotaSession> session;
    // The host's wall clock.
    std::int64_t now = kNow;

    Rig() {
        path_ = home.file("relay-lines");
        fd_ = ::open(path_.c_str(), O_CREAT | O_RDWR | O_TRUNC | O_APPEND | O_CLOEXEC, 0600);
        out_ = std::make_unique<Output>(fd_);
        home.write("ca.pem", pki().caPem);
        client.caBundles = {home.file("ca.pem")};
    }
    ~Rig() {
        session.reset();
        ::close(fd_);
    }

    std::string folder() const { return home.file("relay"); }

    // Every vendor host goes to `port` on 127.0.0.1.
    void routeTo(int port) {
        client.connectTo = [port](const std::string&, int) { return std::optional(std::make_pair(std::string("127.0.0.1"), port)); };
    }

    void start(std::set<SourceKind> enabled) {
        QuotaOptions options;
        options.folder = folder();
        options.version = "9.9.9";
        options.environment = environmentOf(home);
        options.vendors = quota::VendorEnvironment::fixed(home.path.string(), {}, files);
        options.self = AGENTSPEED_RELAY_BINARY;
        options.client = client;
        options.running = [this] { return running; };
        options.antigravity = antigravity;
        session = std::make_unique<QuotaSession>(*out_, std::move(enabled), std::move(options), [this] { return now; });
    }

    void configure(std::set<SourceKind> sources, bool network, bool grokLive = false, std::optional<Salt> salt = std::nullopt) {
        session->setConfig(QuotaConfig{std::move(sources), network, grokLive, false, salt});
    }

    // Ticks until `done` holds (true) or 10 s pass (false).
    bool runUntil(const std::function<bool()>& done) {
        const auto deadline = std::chrono::steady_clock::now() + std::chrono::seconds(10);
        while (std::chrono::steady_clock::now() < deadline) {
            session->tick();
            if (done()) return true;
            std::this_thread::sleep_for(std::chrono::milliseconds(20));
        }
        return false;
    }
    void settle(int ticks = 10) {
        for (int k = 0; k < ticks; ++k) {
            session->tick();
            std::this_thread::sleep_for(std::chrono::milliseconds(20));
        }
    }

    // The lines as written, for a failure's message.
    std::string dump() const { return fixtures::readText(path_); }

    // Every line written so far, as the app decodes it.
    std::vector<remote::RelayMessage> messages() const {
        const remote::LineDecoder decoder(kHost);
        std::vector<remote::RelayMessage> out;
        const auto text = fixtures::readText(path_);
        std::size_t pos = 0;
        while (pos < text.size()) {
            const auto end = text.find('\n', pos);
            const auto line = text.substr(pos, end - pos);
            pos = end + 1;
            auto outcome = decoder.decode(line);
            if (const auto* error = std::get_if<remote::LineError>(&outcome)) ADD_FAILURE() << "the app refuses " << error->field << ": " << line;
            if (auto* message = std::get_if<remote::RelayMessage>(&outcome)) out.push_back(std::move(*message));
        }
        return out;
    }
    std::vector<remote::HostQuota> reports(SourceKind source) const {
        std::vector<remote::HostQuota> out;
        for (const auto& m : messages()) {
            if (const auto* q = std::get_if<remote::HostQuota>(&m); q && q->snapshot.source == source) out.push_back(*q);
        }
        return out;
    }
    std::optional<remote::HostQuota> last(SourceKind source) const {
        auto all = reports(source);
        if (all.empty()) return std::nullopt;
        return all.back();
    }
    bool hasWindows(SourceKind source) const {
        const auto q = last(source);
        return q && !q->snapshot.windows.empty();
    }
    std::vector<SourceKind> removed() const {
        std::vector<SourceKind> out;
        for (const auto& m : messages()) {
            if (const auto* r = std::get_if<remote::HostQuotaRemoved>(&m)) out.push_back(r->source);
        }
        return out;
    }

    void writeCredentials() const {
        home.write(".kimi-code/credentials/kimi-code.json", R"({"access_token":"kimi-token","expires_at":4102444000,"refresh_token":"never"})");
        home.write(".gemini/oauth_creds.json", R"({"access_token":"gemini-token","expiry_date":4102444000000})");
        home.write(".factory/.env", "FACTORY_API_KEY=fk-test\n");
        home.write(".grok/auth.json", R"({"https://auth.x.ai":{"key":"grok-token","expires_at":"2099-12-31T00:00:00Z"}})");
    }

private:
    std::string path_;
    int fd_ = -1;
    std::unique_ptr<Output> out_;
};

// A token count line as the monitor's Codex parsers hand it over.
void feedCodex(const QuotaSession& session, const json::Value& limits, std::int64_t ts, const std::string& file = "/h/.codex/sessions/r.jsonl",
               std::optional<std::int64_t> turnMs = std::nullopt) {
    auto line = quota::rateLimitLineOf(file, ts, limits);
    ASSERT_TRUE(line);
    line->turnMs = turnMs;
    session.codexObserver()(*line);
}

void expectHealthy(const remote::HostQuota& q) {
    EXPECT_TRUE(q.running);
    EXPECT_TRUE(q.signedIn);
    EXPECT_EQ(q.status, remote::HostQuota::Status::Ok);
}

// QUOTAS 10.1: the fixture's salt (hex) and its expected keys by vendor.
json::Value accountCases() {
    static const fixtures::JsonFile file(fixtures::fixtureDir() / "quota-estimate-cases.json");
    return file.root()["accounts"];
}
std::string saltHex() { return *accountCases()["salt"].string(); }
Salt fixtureSalt() { return *saltOf(saltHex()); }
std::string expectedKey(const std::string& vendor) {
    for (const auto& k : accountCases()["keys"].elements()) {
        if (k["vendor"].equals(vendor)) return *k["expected"].string();
    }
    return {};
}

// The ids of the fixture's keys (`acct-1`, `org-1:user-1`), with everything else that must never leave the host.
const std::string kCodexAuth = R"({"auth_mode":"chatgpt","OPENAI_API_KEY":null,"tokens":{"id_token":"secret-id-token",)"
                               R"("access_token":"secret-access-token","refresh_token":"secret-refresh-token","account_id":"acct-1"}})";
const std::string kClaudeAccount = R"({"numStartups":3,"oauthAccount":{"accountUuid":"user-1","emailAddress":"secret@example.com",)"
                                   R"("organizationUuid":"org-1","organizationType":"claude_max",)"
                                   R"("organizationRateLimitTier":"default_claude_max_20x","displayName":"secret-name"}})";

// QUOTAS 5.6: a `.claude.json` of the fixtures' `claudeCodeCache` files, and the bridge's quota file of its `observed`
// join (52 % and 80 %, received 5 minutes before the fixtures' now).
std::string claudeFile(const char* name) {
    static const fixtures::JsonFile file(fixtures::fixtureDir() / "quota-cases.json");
    for (const auto& item : file.root()["claudeCodeCache"]["files"].elements()) {
        if (item["name"].equals(name)) return *item["text"].string();
    }
    ADD_FAILURE() << "no file " << name;
    return {};
}
const std::string kJoinedBridge = R"({"version":1,"receivedMs":1794338473000,"windows":{"five_hour":{"used_percentage":52,)"
                                  R"("resets_at":1794344400},"seven_day":{"used_percentage":80,"resets_at":1794621600}}})";

// The last `quota` line of a source as the relay wrote it.
std::string lastQuotaLine(const std::string& lines, const std::string& source) {
    const auto prefix = R"({"t":"quota","q":{"source":")" + source + "\"";
    std::string found;
    std::size_t pos = 0;
    while (pos < lines.size()) {
        const auto end = lines.find('\n', pos);
        const auto line = lines.substr(pos, end - pos);
        if (line.rfind(prefix, 0) == 0) found = line;
        if (end == std::string::npos) break;
        pos = end + 1;
    }
    return found;
}

std::string codexRateLimits(const std::string& plan) {
    return R"({"limit_id":"codex","plan_type":)" + plan + R"(,"primary":{"used_percent":23.0,"window_minutes":10080,"resets_at":1794897479}})";
}

}  // namespace

TEST(RelayQuotaSession, VendorFixturesThroughTheRelaysReadersAndClient) {
    StubServer vendors(vendorAnswer, &pki().leaf);
    StubServer language([](const std::string& request) -> std::optional<std::string> {
        if (requestLine(request).find("RetrieveUserQuotaSummary") != std::string::npos) return answer(200, body("antigravity"));
        return answer(404, "{}");
    }, &pki().selfSigned);
    Rig rig;
    rig.writeCredentials();
    rig.routeTo(vendors.port());
    rig.antigravity->list = {quota::antigravityServer(4242, {{"https", language.port(), std::string("csrf-1")}})};
    const std::set<SourceKind> sources = {SourceKind::GrokBuild, SourceKind::Kimi, SourceKind::Gemini, SourceKind::Droid, SourceKind::Antigravity};
    rig.running = sources;
    rig.start(sources);
    rig.configure(sources, true, true, fixtureSalt());
    ASSERT_TRUE(rig.runUntil([&] {
        for (const auto source : sources) {
            if (!rig.hasWindows(source)) return false;
        }
        return true;
    })) << rig.dump();

    quota2_test::expectWindows(rig.last(SourceKind::Kimi)->snapshot.windows, vendorCase("kimiCurrent")["expected"]);
    quota2_test::expectWindows(rig.last(SourceKind::Gemini)->snapshot.windows, vendorCase("gemini")["expected"]);
    quota2_test::expectWindows(rig.last(SourceKind::Droid)->snapshot.windows, vendorCase("droid")["expected"]);
    // The live answer is newer than the log's line (QUOTAS 9.2: the newer wins).
    quota2_test::expectWindows(rig.last(SourceKind::GrokBuild)->snapshot.windows, vendorCase("grokApi")["expected"]);
    quota2_test::expectWindows(rig.last(SourceKind::Antigravity)->snapshot.windows, vendorCase("antigravity")["expected"]);
    for (const auto source : sources) {
        SCOPED_TRACE(std::string(sourceId(source)));
        expectHealthy(*rig.last(source));
        EXPECT_EQ(rig.last(source)->snapshot.observedMs, kNow);
        // QUOTAS 10.1: phase 2 sources have no id; their account is the pair (host, source).
        EXPECT_FALSE(rig.last(source)->account);
        EXPECT_FALSE(rig.last(source)->plan);
        EXPECT_FALSE(rig.last(source)->tier);
    }
    EXPECT_EQ(rig.dump().find(saltHex()), std::string::npos);

    // Exactly the headers QUOTAS 9 lists, the host's own credentials, and nothing else.
    std::map<std::string, std::string> byLine;
    for (const auto& request : vendors.requests()) byLine[requestLine(request)] = request;
    ASSERT_EQ(byLine.size(), 5u);
    const auto& kimi = byLine["GET /coding/v1/usages HTTP/1.1"];
    EXPECT_EQ(headerNames(kimi), (std::vector<std::string>{"Host", "User-Agent", "Accept", "Authorization", "Connection"}));
    EXPECT_EQ(headerOf(kimi, "Host"), "api.kimi.com");
    EXPECT_EQ(headerOf(kimi, "User-Agent"), "AgentSpeed/9.9.9 (Linux)");
    EXPECT_EQ(headerOf(kimi, "Authorization"), "Bearer kimi-token");
    EXPECT_EQ(headerOf(byLine["GET /api/billing/limits HTTP/1.1"], "Authorization"), "Bearer fk-test");
    EXPECT_EQ(headerOf(byLine["GET /v1/billing?format=credits HTTP/1.1"], "Authorization"), "Bearer grok-token");
    EXPECT_EQ(headerOf(byLine["GET /v1/billing?format=credits HTTP/1.1"], "x-xai-token-auth"), "xai-grok-cli");
    const auto& quotaRequest = byLine["POST /v1internal:retrieveUserQuota HTTP/1.1"];
    EXPECT_EQ(headerOf(quotaRequest, "Authorization"), "Bearer gemini-token");
    EXPECT_EQ(quotaRequest.substr(quotaRequest.find("\r\n\r\n") + 4), R"({"project":"proj-123"})");
    ASSERT_EQ(language.requests().size(), 1u);
    EXPECT_EQ(headerOf(language.requests()[0], "X-Codeium-Csrf-Token"), "csrf-1");
    EXPECT_EQ(headerOf(language.requests()[0], "Host"), "127.0.0.1:" + std::to_string(language.port()));
    for (const auto& request : vendors.requests()) EXPECT_EQ(request.find("never"), std::string::npos) << "a refresh token is never sent";
}

TEST(RelayQuotaSession, LegacyAnswersAndTheLanguageServersStatusCall) {
    StubServer vendors([](const std::string&) { return answer(200, body("kimiLegacy")); }, &pki().leaf);
    StubServer language([](const std::string& request) -> std::optional<std::string> {
        if (requestLine(request).find("GetUserStatus") != std::string::npos) return answer(200, body("antigravityStatus"));
        return answer(404, "{}");
    }, nullptr);
    Rig rig;
    rig.writeCredentials();
    rig.routeTo(vendors.port());
    rig.antigravity->list = {quota::antigravityServer(7, {{"http", language.port(), std::nullopt}})};
    rig.running = {SourceKind::Kimi, SourceKind::Antigravity};
    rig.start(rig.running);
    rig.configure(rig.running, true);
    ASSERT_TRUE(rig.runUntil([&] { return rig.hasWindows(SourceKind::Kimi) && rig.hasWindows(SourceKind::Antigravity); })) << rig.dump();
    quota2_test::expectWindows(rig.last(SourceKind::Kimi)->snapshot.windows, vendorCase("kimiLegacy")["expected"]);
    quota2_test::expectWindows(rig.last(SourceKind::Antigravity)->snapshot.windows, vendorCase("antigravityStatus")["expected"]);
    ASSERT_EQ(language.requests().size(), 2u);
    EXPECT_EQ(headerOf(language.requests()[0], "X-Codeium-Csrf-Token"), "");
}

TEST(RelayQuotaSession, GrokBuildsLogNeedsNoNetwork) {
    StubServer vendors(vendorAnswer, &pki().leaf);
    Rig rig;
    rig.writeCredentials();
    std::string log;
    for (const auto& line : vendorCase("grokLog")["lines"].elements()) log += *line.string() + "\n";
    rig.home.write(".grok/logs/unified.jsonl", log);
    rig.routeTo(vendors.port());
    rig.start({SourceKind::GrokBuild});
    rig.configure({SourceKind::GrokBuild}, false, true);
    ASSERT_TRUE(rig.runUntil([&] { return rig.hasWindows(SourceKind::GrokBuild); })) << rig.dump();
    const auto q = *rig.last(SourceKind::GrokBuild);
    EXPECT_EQ(q.snapshot.observedMs, *vendorCase("grokLog")["expected"]["observedMs"].truncated());
    quota2_test::expectWindows(q.snapshot.windows, vendorCase("grokLog")["expected"]["windows"]);
    EXPECT_TRUE(q.signedIn);
    EXPECT_FALSE(q.running);
    rig.settle();
    EXPECT_EQ(vendors.connections(), 0);
}

TEST(RelayQuotaSession, ADisabledSourceReadsNothing) {
    StubServer vendors(vendorAnswer, &pki().leaf);
    Rig rig;
    rig.writeCredentials();
    rig.home.write("relay/quota/claude-cli.json",
                   R"({"version":1,"receivedMs":1794338000000,"windows":{"five_hour":{"used_percentage":6,"resets_at":4102000000}}})");
    rig.routeTo(vendors.port());
    rig.running = {SourceKind::Kimi, SourceKind::Codex, SourceKind::ClaudeCode};
    // The quota switches are off: the sources are enabled, the config names none.
    rig.start(rig.running);
    rig.configure({}, true);
    const fixtures::JsonFile codexLine(fixtures::fixtureDir() / "quota-cases.json");
    const auto rateLimits = codexLine.root()["codex"].at(0)["lines"].at(0)["line"]["payload"]["rate_limits"];
    feedCodex(*rig.session, rateLimits, kNow);
    rig.settle();
    EXPECT_TRUE(rig.reports(SourceKind::Kimi).empty());
    EXPECT_TRUE(rig.reports(SourceKind::Codex).empty());
    EXPECT_TRUE(rig.reports(SourceKind::ClaudeCode).empty());
    EXPECT_TRUE(rig.files->touched.empty());
    EXPECT_EQ(vendors.connections(), 0);

    // Switched on in the config, but disabled in Data sources (`start.sources`): still nothing.
    Rig disabled;
    disabled.writeCredentials();
    disabled.routeTo(vendors.port());
    disabled.running = {SourceKind::Kimi, SourceKind::Codex};
    disabled.start({});
    disabled.configure({SourceKind::Kimi, SourceKind::Codex}, true);
    feedCodex(*disabled.session, rateLimits, kNow);
    disabled.settle();
    EXPECT_TRUE(disabled.reports(SourceKind::Kimi).empty());
    EXPECT_TRUE(disabled.reports(SourceKind::Codex).empty());
    EXPECT_TRUE(disabled.files->touched.empty());
    EXPECT_EQ(vendors.connections(), 0);
}

TEST(RelayQuotaSession, NothingAsksWhileTheNetworkIsOffOrTheAgentIsNotRunning) {
    StubServer vendors(vendorAnswer, &pki().leaf);
    Rig rig;
    rig.writeCredentials();
    rig.routeTo(vendors.port());
    rig.running = {SourceKind::Kimi};
    rig.start({SourceKind::Kimi});
    rig.configure({SourceKind::Kimi}, false);
    ASSERT_TRUE(rig.runUntil([&] { return rig.last(SourceKind::Kimi).has_value(); })) << rig.dump();
    rig.settle();
    auto q = *rig.last(SourceKind::Kimi);
    EXPECT_EQ(q.status, remote::HostQuota::Status::NetworkOff);
    EXPECT_TRUE(q.snapshot.windows.empty());
    EXPECT_TRUE(rig.files->touched.empty()) << "no credential is looked at without a request";
    EXPECT_EQ(vendors.connections(), 0);

    // The network on, the agent not running on the host: signed in, but nothing asked.
    rig.running.clear();
    rig.configure({SourceKind::Kimi}, true);
    ASSERT_TRUE(rig.runUntil([&] { return rig.last(SourceKind::Kimi)->status == remote::HostQuota::Status::NotRunning; })) << rig.dump();
    rig.settle(30);
    q = *rig.last(SourceKind::Kimi);
    EXPECT_TRUE(q.signedIn);
    EXPECT_FALSE(q.running);
    EXPECT_EQ(vendors.connections(), 0);
}

TEST(RelayQuotaSession, AHostWithoutCaCertificatesSaysSo) {
    StubServer vendors(vendorAnswer, &pki().leaf);
    Rig rig;
    rig.writeCredentials();
    rig.routeTo(vendors.port());
    rig.client.caBundles = {rig.home.file("no-such-bundle.pem")};
    rig.running = {SourceKind::Droid};
    rig.start({SourceKind::Droid});
    rig.configure({SourceKind::Droid}, true);
    ASSERT_TRUE(rig.runUntil([&] {
        const auto q = rig.last(SourceKind::Droid);
        return q && q->status == remote::HostQuota::Status::NoCertificates;
    })) << rig.dump();
    EXPECT_EQ(vendors.connections(), 0);
}

TEST(RelayQuotaSession, CodexAndTheClaudeCodeBridgeFile) {
    Rig rig;
    rig.home.write(".codex/auth.json", R"({"auth_mode":"chatgpt"})");
    rig.home.write(".claude.json", R"({"oauthAccount":{"emailAddress":"never read"}})");
    rig.home.write("relay/quota/claude-cli.json", R"({"version":1,"receivedMs":1794338685000,"windows":{"five_hour":)"
                                                  R"({"used_percentage":6,"resets_at":1794354000},"seven_day":{"used_percentage":86,"resets_at":1794448800}}})");
    rig.running = {SourceKind::Codex};
    rig.start({SourceKind::Codex, SourceKind::ClaudeCode});
    rig.configure({SourceKind::Codex, SourceKind::ClaudeCode}, false);
    const fixtures::JsonFile cases(fixtures::fixtureDir() / "quota-cases.json");
    const auto codexCase = cases.root()["codex"].at(0);
    const auto line = codexCase["lines"].at(0)["line"];
    feedCodex(*rig.session, line["payload"]["rate_limits"], *codexCase["expected"]["observedMs"].truncated());
    ASSERT_TRUE(rig.runUntil([&] { return rig.hasWindows(SourceKind::Codex) && rig.hasWindows(SourceKind::ClaudeCode); })) << rig.dump();

    const auto codex = *rig.last(SourceKind::Codex);
    EXPECT_EQ(codex.snapshot.observedMs, *codexCase["expected"]["observedMs"].truncated());
    quota2_test::expectWindows(codex.snapshot.windows, codexCase["expected"]["windows"]);
    expectHealthy(codex);
    const auto claude = *rig.last(SourceKind::ClaudeCode);
    EXPECT_EQ(claude.snapshot.observedMs, 1794338685000);
    ASSERT_EQ(claude.snapshot.windows.size(), 2u);
    EXPECT_EQ(claude.snapshot.windows[0].resetsAtMs, 1794354000000);
    EXPECT_DOUBLE_EQ(claude.snapshot.windows[1].usedPercent, 86);
    EXPECT_TRUE(claude.signedIn);
    EXPECT_FALSE(claude.running);

    // A source switched off goes, and its snapshot with it.
    rig.configure({SourceKind::ClaudeCode}, false);
    rig.settle(3);
    EXPECT_EQ(rig.removed(), std::vector<SourceKind>{SourceKind::Codex});
    feedCodex(*rig.session, line["payload"]["rate_limits"], kNow);
    rig.settle(3);
    EXPECT_EQ(rig.reports(SourceKind::Codex).size(), 1u);
    // An unchanged report is not sent again.
    EXPECT_EQ(rig.reports(SourceKind::ClaudeCode).size(), 1u);
}

// REMOTE 11.3: the host's Claude Code usage cache joins its bridge file; each window carries its own time.
TEST(RelayQuotaSession, TheClaudeCodeUsageCacheJoinsTheBridgeFile) {
    Rig rig;
    rig.home.write(".claude.json", claudeFile("observed"));
    rig.home.write("relay/quota/claude-cli.json", kJoinedBridge);
    rig.start({SourceKind::ClaudeCode});
    rig.configure({SourceKind::ClaudeCode}, false);
    const auto joined = [&] {
        const auto q = rig.last(SourceKind::ClaudeCode);
        return q && q->snapshot.windows.size() == 3 && q->plan;
    };
    ASSERT_TRUE(rig.runUntil(joined)) << rig.dump();
    const auto claude = *rig.last(SourceKind::ClaudeCode);
    static const fixtures::JsonFile cases(fixtures::fixtureDir() / "quota-cases.json");
    for (const auto& item : cases.root()["claudeCodeCache"]["joins"].elements()) {
        if (item["name"].equals("observed")) quota2_test::expectWindows(claude.snapshot.windows, item["expected"]["windows"]);
    }
    EXPECT_EQ(claude.snapshot.observedMs, 1794338473000);
    ASSERT_EQ(claude.snapshot.windows[2].name, "Fable");
    EXPECT_EQ(claude.snapshot.windows[2].observedMs, 1794330373747);
    EXPECT_EQ(claude.snapshot.windows[0].observedMs, 1794338473000);
    EXPECT_EQ(lastQuotaLine(rig.dump(), "claudeCode"),
              R"({"t":"quota","q":{"source":"claudeCode","observedMs":1794338473000,"windows":[)"
              R"({"kind":"fiveHour","name":null,"minutes":300,"usedPercent":52,"resetsAtMs":1794344400000,"observedMs":1794338473000},)"
              R"({"kind":"sevenDay","name":null,"minutes":10080,"usedPercent":80,"resetsAtMs":1794621600000,"observedMs":1794338473000},)"
              R"({"kind":"modelWeek","name":"Fable","minutes":10080,"usedPercent":100,"resetsAtMs":1794621599593,"observedMs":1794330373747}],)"
              R"("running":false,"signedIn":true,"status":"ok","account":null,"plan":"claude_max","tier":"default_claude_max_20x"}})");
    // The uuids stay on the host.
    EXPECT_EQ(rig.dump().find("6f1c2a7e-0b3d-4c5e-9f8a-1b2c3d4e5f60"), std::string::npos);
    EXPECT_EQ(rig.dump().find("user@example.com"), std::string::npos);

    // Another account signed in: the cache is not this account's, and the bridge's windows go alone, without times.
    rig.home.write(".claude.json", claudeFile("otherAccount"));
    rig.home.touch(".claude.json", 5);
    rig.now += 61'000;
    ASSERT_TRUE(rig.runUntil([&] { return rig.last(SourceKind::ClaudeCode)->snapshot.windows.size() == 2; })) << rig.dump();
    const auto alone = *rig.last(SourceKind::ClaudeCode);
    EXPECT_EQ(alone.snapshot.observedMs, 1794338473000);
    for (const auto& w : alone.snapshot.windows) EXPECT_FALSE(w.observedMs);
    EXPECT_EQ(lastQuotaLine(rig.dump(), "claudeCode").find("\"observedMs\":1794338473000}"), std::string::npos) << rig.dump();
}

// Without the bridge's file the cache alone is the snapshot, unchanged; Claude Code out of the config, its line goes.
TEST(RelayQuotaSession, TheUsageCacheAloneIsAClaudeCodeSnapshot) {
    Rig rig;
    rig.home.write(".claude.json", claudeFile("observed"));
    rig.start({SourceKind::ClaudeCode});
    rig.configure({SourceKind::ClaudeCode}, false);
    ASSERT_TRUE(rig.runUntil([&] { return rig.hasWindows(SourceKind::ClaudeCode); })) << rig.dump();
    const auto claude = *rig.last(SourceKind::ClaudeCode);
    EXPECT_EQ(claude.snapshot.observedMs, 1794330373747);
    ASSERT_EQ(claude.snapshot.windows.size(), 3u);
    for (const auto& w : claude.snapshot.windows) EXPECT_FALSE(w.observedMs);
    rig.configure({}, false);
    rig.settle(3);
    EXPECT_EQ(rig.removed(), std::vector<SourceKind>{SourceKind::ClaudeCode});
}

TEST(RelayQuotaSession, AccountKeysPlansAndTiersFromTheHostsSignIns) {
    Rig rig;
    rig.home.write(".codex/auth.json", kCodexAuth);
    rig.home.write(".claude.json", kClaudeAccount);
    rig.running = {SourceKind::Codex, SourceKind::ClaudeCode};
    rig.start({SourceKind::Codex, SourceKind::ClaudeCode});
    const std::set<SourceKind> sources = {SourceKind::Codex, SourceKind::ClaudeCode};

    // Without a salt (an older app): no account, but the plans and the tier.
    rig.configure(sources, false);
    const auto promax = codexRateLimits(R"("promax")");
    json::Document limits;
    ASSERT_TRUE(limits.parse(promax));
    feedCodex(*rig.session, limits.root(), kNow - 60'000);
    ASSERT_TRUE(rig.runUntil([&] { return rig.hasWindows(SourceKind::Codex) && rig.last(SourceKind::ClaudeCode); })) << rig.dump();
    auto codex = *rig.last(SourceKind::Codex);
    EXPECT_FALSE(codex.account);
    EXPECT_EQ(codex.plan, "promax");
    EXPECT_FALSE(codex.tier);
    auto claude = *rig.last(SourceKind::ClaudeCode);
    EXPECT_FALSE(claude.account);
    EXPECT_EQ(claude.plan, "claude_max");
    EXPECT_EQ(claude.tier, "default_claude_max_20x");

    // The salt arrives: the keys follow at once, as the app computes them.
    rig.configure(sources, false, false, fixtureSalt());
    ASSERT_TRUE(rig.runUntil([&] { return rig.last(SourceKind::Codex)->account && rig.last(SourceKind::ClaudeCode)->account; })) << rig.dump();
    codex = *rig.last(SourceKind::Codex);
    EXPECT_EQ(codex.account, expectedKey("codex"));
    EXPECT_EQ(codex.plan, "promax");
    claude = *rig.last(SourceKind::ClaudeCode);
    EXPECT_EQ(claude.account, expectedKey("claude"));
    EXPECT_EQ(claude.plan, "claude_max");
    EXPECT_EQ(claude.tier, "default_claude_max_20x");
    // Nothing changed: nothing sent again.
    const auto sent = rig.reports(SourceKind::Codex).size();
    rig.settle(5);
    EXPECT_EQ(rig.reports(SourceKind::Codex).size(), sent);

    // A newer Codex writes no plan: the account's own stays.
    const auto unnamed = codexRateLimits("null");
    ASSERT_TRUE(limits.parse(unnamed));
    feedCodex(*rig.session, limits.root(), kNow - 30'000);
    ASSERT_TRUE(rig.runUntil([&] { return rig.last(SourceKind::Codex)->snapshot.observedMs == kNow - 30'000; })) << rig.dump();
    EXPECT_EQ(rig.last(SourceKind::Codex)->plan, "promax");

    // `codex login` with another account: a new key, and that account's plan is not known yet.
    rig.home.write(".codex/auth.json", R"({"auth_mode":"chatgpt","tokens":{"account_id":"acct-2"}})");
    rig.home.touch(".codex/auth.json", 5);
    rig.now += 61'000;
    ASSERT_TRUE(rig.runUntil([&] { return rig.last(SourceKind::Codex)->account != expectedKey("codex"); })) << rig.dump();
    codex = *rig.last(SourceKind::Codex);
    EXPECT_EQ(codex.account, accountKey(fixtureSalt(), "codex", "acct-2"));
    EXPECT_FALSE(codex.plan);

    // A plan or tier that is not plan text is none.
    rig.home.write(".claude.json", R"({"oauthAccount":{"organizationUuid":"org-1","accountUuid":"user-1","organizationType":"Claude Max"}})");
    rig.home.touch(".claude.json", 5);
    rig.now += 61'000;
    ASSERT_TRUE(rig.runUntil([&] { return !rig.last(SourceKind::ClaudeCode)->tier; })) << rig.dump();
    claude = *rig.last(SourceKind::ClaudeCode);
    EXPECT_EQ(claude.account, expectedKey("claude"));
    EXPECT_FALSE(claude.plan);

    // Switched off and on again with another salt: new keys, nothing kept from before.
    Salt other = fixtureSalt();
    other[0] ^= 0xFF;
    rig.configure({}, false, false, other);
    rig.configure(sources, false, false, other);
    ASSERT_TRUE(rig.runUntil([&] {
        const auto q = rig.last(SourceKind::ClaudeCode);
        return q && q->account == accountKey(other, "claude", "org-1:user-1");
    })) << rig.dump();

    // The salt, the ids and every other value of those files stay on the host.
    const auto written = rig.dump();
    for (const auto& secret : {saltHex(), std::string("acct-1"), std::string("acct-2"), std::string("org-1"), std::string("user-1"),
                               std::string("secret"), std::string("example.com")}) {
        EXPECT_EQ(written.find(secret), std::string::npos) << secret;
    }
}

// REMOTE 11.1 with several Codex homes: the line shown, its account and its plan, whoever is signed in to the default home;
// anybody's sign-in counts as signed in.
TEST(RelayQuotaSession, SeveralCodexHomesReportTheShownAccount) {
    Rig rig;
    const std::string accounts = ".local/share/orca/codex-accounts/";
    rig.home.write(accounts + "a/home/auth.json", R"({"auth_mode":"chatgpt","tokens":{"account_id":"acct-a"}})");
    rig.home.write(accounts + "b/home/auth.json", R"({"auth_mode":"chatgpt","tokens":{"account_id":"acct-b"}})");
    rig.running = {SourceKind::Codex};
    rig.start({SourceKind::Codex});
    quota::CodexHomes homes;
    homes.several = true;
    homes.orcaFolders = paths::OrcaCodexFolders::of(environmentOf(rig.home), rig.home.path.string()).all();
    rig.session->codexHomesObserver()(homes);
    rig.configure({SourceKind::Codex}, false, false, fixtureSalt());

    const auto limits = [](const std::string& plan, int percent, std::int64_t resetsAtMs) {
        return R"({"limit_id":"codex","plan_type":)" + plan + R"(,"primary":{"used_percent":)" + std::to_string(percent) +
               R"(,"window_minutes":10080,"resets_at":)" + std::to_string(resetsAtMs / 1000) + "}}";
    };
    constexpr std::int64_t kDay = 86'400'000;
    const auto feed = [&](const std::string& account, const std::string& text, std::int64_t ts, std::int64_t turnMs) {
        json::Document doc;
        ASSERT_TRUE(doc.parse(text));
        feedCodex(*rig.session, doc.root(), ts, rig.home.file(accounts + account + "/home/sessions/r.jsonl"), turnMs);
    };
    feed("a", limits(R"("pro")", 20, kNow + kDay), kNow - 50'000, kNow - 60'000);
    feed("b", limits("null", 60, kNow + 3 * kDay), kNow - 30'000, kNow - 40'000);
    const auto keyOf = [](const char* id) { return accountKey(fixtureSalt(), "codex", id); };
    ASSERT_TRUE(rig.runUntil([&] { return rig.hasWindows(SourceKind::Codex); })) << rig.dump();
    auto q = *rig.last(SourceKind::Codex);
    EXPECT_TRUE(q.signedIn) << "nobody is signed in to ~/.codex";
    EXPECT_EQ(q.snapshot.observedMs, kNow - 30'000);
    EXPECT_EQ(q.account, keyOf("acct-b"));
    EXPECT_FALSE(q.plan) << "the other account's plan is not its";

    // B works on; a turn in A takes the line, with A's windows, account and plan.
    feed("b", limits("null", 61, kNow + 3 * kDay), kNow - 20'000, kNow - 40'000);
    feed("a", limits("null", 21, kNow + kDay), kNow - 25'000, kNow - 26'000);
    ASSERT_TRUE(rig.runUntil([&] { return rig.last(SourceKind::Codex)->account == keyOf("acct-a"); })) << rig.dump();
    q = *rig.last(SourceKind::Codex);
    EXPECT_EQ(q.snapshot.observedMs, kNow - 25'000);
    ASSERT_EQ(q.snapshot.windows.size(), 1u);
    EXPECT_DOUBLE_EQ(q.snapshot.windows.front().usedPercent, 21);
    EXPECT_EQ(q.plan, "pro");

    // One home again: the newest line and the default sign-in, as ever.
    rig.session->codexHomesObserver()(quota::CodexHomes{});
    ASSERT_TRUE(rig.runUntil([&] { return !rig.last(SourceKind::Codex)->account; })) << rig.dump();
    EXPECT_EQ(rig.last(SourceKind::Codex)->snapshot.observedMs, kNow - 20'000);
    for (const auto* id : {"acct-a", "acct-b"}) EXPECT_EQ(rig.dump().find(id), std::string::npos) << id;
}

TEST(RelayQuotaSession, NoAccountWithoutAnId) {
    Rig rig;
    rig.home.write(".codex/auth.json", R"({"auth_mode":"apikey","OPENAI_API_KEY":"sk-secret"})");
    rig.home.write(".claude.json", R"({"oauthAccount":{"emailAddress":"secret@example.com"}})");
    rig.start({SourceKind::Codex, SourceKind::ClaudeCode});
    rig.configure({SourceKind::Codex, SourceKind::ClaudeCode}, false, false, fixtureSalt());
    ASSERT_TRUE(rig.runUntil([&] { return rig.last(SourceKind::Codex) && rig.last(SourceKind::ClaudeCode); })) << rig.dump();
    for (const auto source : {SourceKind::Codex, SourceKind::ClaudeCode}) {
        const auto q = *rig.last(source);
        EXPECT_FALSE(q.account);
        EXPECT_FALSE(q.plan);
        EXPECT_FALSE(q.tier);
    }
    EXPECT_TRUE(rig.last(SourceKind::ClaudeCode)->signedIn);
    EXPECT_EQ(rig.dump().find("secret"), std::string::npos);
}
