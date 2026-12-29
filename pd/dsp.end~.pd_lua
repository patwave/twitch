-- fin du calcul du son : un bang par bloc, tout de suite, quand Pd arrive à cet objet (tout ce qui est branché avant est calculé)
local dspend = pd.Class:new():register("dsp.end~")
function dspend:initialize(sel, atoms)
  self.inlets = {SIGNAL}
  self.outlets = 1
  return true
end
function dspend:dsp(samplerate, blocksize) end
function dspend:perform(in1) self:outlet(1, "bang", {}) end
