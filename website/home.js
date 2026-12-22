// The plot in the hero: one row per elevation (210 to -30 degrees), one character per
// frequency (187.5 Hz to 24 kHz). "(" is 0 dB and each following character is 1 dB less.
// Read back from assets/screenshots/hrtf-viewer-dark.png.
const ROWS = [
 ">>>=<<<<;::988765432222223334456667889999878;@DDB?<:8654333456666666555568:<>@BCCBA@?>>==<<=>>?@@@@@@?>=<;;;<=?@ABCEGKLJGFFFFFFF",
 ">>>=<<<<;::988765432222222333445666788888766:?FNHB><97543334456666665555689;=?ABBBA@@??>>>>>?@@AAAAA@?>=<;;<<>?@ABCCCDDDDDDDDDEF",
 ">>>><<<<;::9887654322222222334445566788876558<BJNE@<:8643334456666665555689;<>@AAAAA@@@@@@@@AABBBBBA@?>=<;;<=>@ABBBA@@@@AABBBCCD",
 ">>>><<<<;::9887654322222222233344556677665436:>CGEA>:8643334455666665555679:<=>@@@@@AAAABBBBBCCCCBBA@?>=<<<<=?@ABBB@?==>?@@AABBB",
 ">>>><<<<;::98876543322222222233344456666542248<?CDB><9643334455666666555678:;<=>??@@@AABBCCDDEEDDDCBA@>=<<<<=>@AABA@><<<=>?@@AAB",
 ">>>><<<<;::988765433221222222223344455544210269<@BB@<:7543344566666665556689:;<=>>>?@@AABCDEFGGFFEDDBA@>=<<<=>?@@AA@><<<<=>>?@@A",
 ">>>>=<<<;::9987654332212222222222334444321/.148:=@BB?<9654445666777666556689::<<<==>>?@@ABCDFHIIIHGFEDBA?>>>>?@@AAA@?=<<<==>>?@@",
 ">>>>=<<<<;:9987654332211222222222223333210.-0269<>ADC?<976566677777776666789::;<<<<==>>>??@BDFGIJJJIHGEDBA@@@ABBCCCB@>=<==>>?@@A",
 ">>>>=<<<<;:998865443221122222222222222210.-,.147:<?DIG@<98777888888887777889:;<<<<<<<====>>@ACEFGIIIIIGFECCBCDDEFGGFDA?>>>?@@ABB",
 ">>>>=<<<<;::9886544322112222111122222210/.,+-0368:=@DKG@<:9889999999888889::<<<===<<<<<<<==>@BCDFFGGGGFFDCCCDDFGHILMIDB@@@AABCDE",
 ">>>>=<<<<;::9887644322212221111111111110.-+*,/2479:<>?@?=<::::::::::99999:;<=>>>>>>===<<<==>@ACDEFFFFFEDCBBBCDEFGILPOHDCBBBCDDEF",
 ">>>>=<<<<;::988764432221121111111111110/.,**+.14678::::::::::::::::::99::;<>@AABA@@?>>>==>>?ABDEFGGGGFFDCBBBCDFGHJLRSJFEDDEEFFGH",
 ">>>>=<<<<;::988764432221121111100000000..,*)+.13467888877899:::::::::99::<=?ACEFFEDBA@@@@@@BCEGHIIJJJIIHFFFFGHJKMOTZSLIHHIIJKLNO",
 ">>>>=<<<<;::98876543222221111100000000/.-+)(*-024566665556789:::::::9999:;<>@BEGJKJHGEDDDDDFGIKMNOOPPPOOOPQRTVVVTRPMJIIJMPTXZWTR",
 ">>>>=<<<<;::99876543222221111000000000/.-+)(*-0234455444446789::::::99889:;=>@BDFGJLMLLJIIIIJLNOPQPPNMKIHFFFFFGGGGFEDDEHJKJJIIHH",
 ">>>>=<<<<;::99876543222221111000000000/.,+)(*-02344443323456789:::::988889:<=>?@ABCDEFGGGGGGGHIJJJJIHFECA@??@@ABBBBAAABDEFFEEDDD",
 ">>>>=<<<<<::9987654322221111100000000/..,+)(*-/1234433222346789:::::998889:;<<=>>??@@ABBBCCDDEFFFFFFDCB@>=<<=>>>????>?@BCDDDDCCC",
 ">>>>=<<<<<::9987654322221111000000000/..,+)(*-/1233332222245789::::::98889::;<<<<===>>>?@@AABCDDDDDCBA@><<;;;<<==>>>=>@BCDDDDDCC",
 ">>>>=<<<<<::9987654322221111000000000/..,+)(*-/1233332222245689::::::998899::;;;<<<<<<==>>?@ABBCCCBBA@?=<;:::;<<=====>?BDEFFEDDD",
 ">>>>=<<<<<::9987654322211111000000000/..-+)(*-01233332222245689::;;;::99999::::::::;;;<<=>>@@ABBBBBBA@?=<;:::;<<<====>@CFGHHGFED",
 ">>>>=<<<<<:::987654322211110000000000//.-+)(*-02334433222245789:;<<<;:::99:::::::::::;;<<=>?@AABBBBBA@?><;::;<<<=====>@DGJKJIHFF",
 ">>>>=<<<<<::9987654322111110000000000//.-+*(+.0234444322234578::;<<<<;:::::::::::::::;;<<>>@@ABBBBBBA@?>=<;;;<<<=====>@DGJLNKJIG",
 ">>>>=<<<<<::99876543221111000000000000/..,*)+.1244444432234679:;<====<<;::::::::::::::;<<>?@ABBBBCCBBA@?><<<<<======>>@CFJNWZSNL",
 ">>>>=<<<<<::99876543221111000000000000/..,*)+.1244444432234679:;<====<<;::::::::::::::;<<>?@ABBBBCCBBA@?><<<<<======>>@CFJNWZSNL",
 ">>>>=<<<<<::99876543221111000000000000/..,*)+.1244444432234679:;<====<<;::::::::::::::;<<>?@ABBBBCCBBA@?><<<<<======>>@CFJNWZSNL",
 ">>>>=<<<<<::988654321100000000/000000100/.,,.246777766544578:<>@BDFHJIEB?>=<<<<<;;::;;<<<>?ABCCCCCCCBBBA@@???@@@@@@?>>>>>?????@@",
 ">>>>=<<<<<::988654321100000000/000000100/.,,.246777766544578:<>@BDFHJIEB?>=<<<<<;;::;;<<<>?ABCCCCCCCBBBA@@???@@@@@@?>>>>>?????@@",
 ">>>>=<<<<<::988654321100000000/000000100/.,,.246777766544578:<>@BDFHJIEB?>=<<<<<;;::;;<<<>?ABCCCCCCCBBBA@@???@@@@@@?>>>>>?????@@",
 ">>>>=<<<<;::98765422100000000/000001122210..14689988877778:<?BDHLRXNHDA>=<;;::::::99999:::<=?ABBCCCCCCCCCDFIJKJIHFDB?=;::::::::;",
 ">>>>=<<<<;::98764321000//00000000011222221003689::9998889;=@DGLRZRLHEB?=<;::::::9988888889:;=>@ABBBBBAA@@@ACFINSQKGB>;988888899:",
 ">>>>=<<<<;:98876432100////000000001222333222589:::::::::<>BFJQXVQMJGDB@><<<;;:::998888777889;<>>??@??>>=<<<>@BFJTQGA=:877778889:",
 ">>>>=<<<<;:9886543210//////0000001222344444479:::;;;<<<>@CGJLLNOPPNJHECA@?>>=<<;::98877767789:<<====<<;::::;=@BFMNE?;8666778889:",
 ">>>>=<<<<;:9886542210/////0000001222345566679:::;<<<=>?@BDFFGILQXSMJGFFFGIHECA?=<;:98876666789::;;;;:::9888:<>AEIHC>:86678899:::",
 ">>>>=<<<<::9876542200/..//0000011223456678899::;<<<>>?@BBBCDFILJHEB@?>>>?ADFFDB?=<::8877666789:::::::9888789;=@CEEB>:8889:::;;<<",
 ">>>>=<<<;::9876542100/..//000011223456789:::9::;<=>?@@AAAACEHIFC@><;:98889:<=>>=<;:98877777889::::::99887789:=?ABCB@=<;<<=>>>>==",
 ">>>><<<<;::9876532100/../000012223456789::;:9:;<=>?@@A@@@BEHGC@=<:976544456889:::99888888889:::::::::9888789:<=?@ABCCCDDDDDCBA@@",
 ">>>><<<<;::8876432100/.//000122234566889:::::;<=>?@AA@@@ADJFA><:8765432223456778888888889::;;;;:::::::988888:;<<=>>?@CFJLMMJIFEC",
 ">>>><<<<;:98876432100/.//001222345667889::::<=>@@AAA@??@CJJA=:8765432110112345667777889:;<==<<<;;;;::::988889::;;<<<<<>@BCDEFFGG",
 ">>>=<<<<;:98876432100///0011223456678888889:?CCCBA@?>>>@DTC=:8654322100/00224456677889:;<>?>=<<<<<<<;;::988889:::::::;<>???@ABDF",
 ">>>=<<<<;:98876432100///0012234566778888777:AVFB@?>=<<<>CG?:8654322100///012345677889:;<>@?><<<<<<<<<<<;:98889::::;;<=>>====>@BD",
 ">>>=<<<<;:98876432100//001223456677777766667<@?>=<;::::<@B=97544322100///01234668899::<=>??=<<<<<==>>>=<:98889::<<=>AB?<;;;<<>@B",
 ">>>=<<<;;:98876432100000012345677777766654458:::::99889:>@<96543322100///012456789::;<<=>>>>====>>????>=;:999:;<>@CII?;9999:;<>?",
 ">>>=<<<;::9887643221000012234677877766554322467888777779<><9754433221000012345689::;;<<<=>>>>>>?@@AABA@><:::;<>?BFLE>9767789::<<",
 ">>>=<<<;::9887643221000012345678877665543211245666665667:<<:865544322110112346789::;<<<<=>?@@@AABCDDEDC@>=<=>@BEGFA<965556788::;",
 ">>>=<<<;::98876432210001223467888766554432001244444444568;=;986665443222222456789::;<<<<=>@BDDDEFGHJJJHFDBBCDFGFB?<964344567889:",
 ">>>=<<<;::988764422110112345688887665443210.0123444444456:<<;:8887665432223456789::;<<<=>?BEIKKKLMORXZVPLJHFDCA@><:753234466789:",
 ">>>=<<<;::98876543221112234578998766544321/..0223333333468<>=<;:::986543233456788::;<<==>@BFLVZSQONMLJHFDA@>>=<<;:8642234466889:",
 ">>>=<<<;::98876543221112245678998766544320.-.0122333222347:>@@?>>=<:86543334566789:;<<=>?@BDHJLLKJIHGECA?=<;::::98764323456789::",
 ">>>=<<<;::98876543222122345679998766544320.-.01222222222469<@DEECA><97543344566789:;<<>>?@ABDFGGHGGFDCA><::999999876533456789:;<"
];

(() => {
  const STEPS = 128, SPACING = 187.5;
  const plot = document.getElementById("plot");
  const slice = document.getElementById("slice");
  const slider = document.getElementById("elevation");
  const readout = document.getElementById("where");
  const curve = document.querySelector("#curve path");
  const play = document.getElementById("play");
  if (!plot) return;

  const levels = (elevation) => [...ROWS[(210 - elevation) / 5]].map((c) => 40 - c.charCodeAt(0));

  const describe = (e) => {
    if (e === 0) return "straight ahead";
    if (e === 90) return "straight up";
    if (e === 180) return "straight behind";
    if (e < 0) return "in front, below";
    if (e < 90) return "in front, above";
    return e < 180 ? "behind, above" : "behind, below";
  };

  const show = (elevation) => {
    slider.value = elevation;
    slider.setAttribute("aria-valuetext", `${elevation} degrees, ${describe(elevation)}`);
    readout.textContent = `${elevation}°, ${describe(elevation)}`;
    slice.style.top = `${((210 - elevation) / 5 + 0.5) / 49 * 100}%`;
    const line = levels(elevation).map((db, i) => `H${i}V${-db}H${i + 1}`).join("");
    curve.setAttribute("d", `M0 50${line}V50Z`);
    sound?.aim(elevation);
  };

  // Noise through a linear-phase filter with the magnitudes of the selected row.
  let sound = null;
  const createSound = () => {
    const context = new AudioContext({ sampleRate: 48000 });
    const noise = context.createBuffer(1, 4 * 48000, 48000);
    const samples = noise.getChannelData(0);
    for (let i = 0; i < samples.length; i++) samples[i] = Math.random() * 2 - 1;
    const source = new AudioBufferSourceNode(context, { buffer: noise, loop: true });
    const volume = new GainNode(context, { gain: 0.3 });
    volume.connect(context.destination);
    let current = null;
    const aim = (elevation) => {
      const gains = levels(elevation).map((db) => 10 ** (db / 20));
      const size = 2 * STEPS;
      const filter = context.createBuffer(1, size, 48000);
      const taps = filter.getChannelData(0);
      for (let n = 0; n < size; n++) {
        let sum = gains[0];
        for (let k = 1; k <= STEPS; k++) sum += (k < STEPS ? 2 : 1) * gains[k - 1] * Math.cos((2 * Math.PI * k * (n - STEPS)) / size);
        taps[n] = (sum / size) * (0.5 - 0.5 * Math.cos((2 * Math.PI * n) / size));
      }
      const convolver = new ConvolverNode(context, { buffer: filter, disableNormalization: true });
      const fade = new GainNode(context, { gain: 0 });
      source.connect(convolver).connect(fade).connect(volume);
      const now = context.currentTime;
      fade.gain.setTargetAtTime(1, now, 0.015);
      if (current) {
        const old = current;
        old.fade.gain.cancelScheduledValues(now);
        old.fade.gain.setTargetAtTime(0, now, 0.015);
        setTimeout(() => { source.disconnect(old.convolver); old.fade.disconnect(); }, 150);
      }
      current = { convolver, fade };
    };
    source.start();
    return { context, aim };
  };

  play.addEventListener("click", async () => {
    const on = play.getAttribute("aria-pressed") !== "true";
    if (!sound) { sound = createSound(); sound.aim(+slider.value); }
    play.setAttribute("aria-pressed", on);
    play.textContent = on ? "Stop" : "Play noise";
    await (on ? sound.context.resume() : sound.context.suspend());
  });

  const follow = (event) => {
    const box = plot.getBoundingClientRect();
    const row = Math.min(Math.max(Math.floor((event.clientY - box.top) / box.height * 49), 0), 48);
    const elevation = 210 - row * 5;
    if (elevation !== +slider.value) show(elevation);
  };
  plot.addEventListener("pointermove", (event) => { if (event.pointerType === "mouse") follow(event); });
  plot.addEventListener("click", follow);
  slider.addEventListener("input", () => show(+slider.value));
  show(+slider.value);
})();
