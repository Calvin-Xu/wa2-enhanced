// Independently authored from core_vm_oracle expression measurements.
// Original instructions are not reproduced. Unsupported operand domains fail
// explicitly; owner resolution is bounded to the currently executing frame.
using System;
using System.IO;

public static class CoreExpressions
{
    public static object Resolve(Wa2Script owner,Wa2Var operand)
    {
        if(owner._engine.Script!=owner)throw new InvalidOperationException("Expression owner is not active");
        return (object)operand.Get(owner);
    }
    public static int Int(object value)
    {
        if(value is int i)return i;
        if(value is not float f)throw new NotSupportedException("Numeric value required");
        // Original x87 conversion truncates to signed 64 bits, then uses low 32.
        // The invalid-conversion indefinite value also has zero low 32 bits.
        if(!float.IsFinite(f)||(double)f>=9223372036854775808.0||(double)f< -9223372036854775808.0)return 0;
        return unchecked((int)(long)f);
    }
    private static float Float(object value)=>value is float f?f:value is int i?(float)i:throw new NotSupportedException("Numeric value required");
    private static void Numeric(object value)
    {if(value is not int && value is not float)throw new NotSupportedException("Original rejects this numeric operand domain");}
    private static void Assignable(Wa2Var operand)
    {if(operand.CmdType!=CmdType.GLOBAL_VAR&&operand.CmdType!=CmdType.LOCAL_VAR)throw new NotSupportedException("Original requires an assignable reference");}
    private static void Write(Wa2Script owner,Wa2Var reference,object value)
    {
        Assignable(reference);Numeric(value);
        if(reference.CmdType==CmdType.GLOBAL_VAR)owner._engine.GameFlags[reference.IntValue]=Int(value);
        else TrialLocals.Write(owner,reference.IntValue,(int)reference.ValType,reference.IntValue<26?(object)Int(value):value);
    }
    private static Wa2Var Literal(object value)
    {
        if(value is int i)return new(){CmdType=CmdType.VAR,ValType=ValueType.INT,IntValue=i};
        if(value is float f)return new(){CmdType=CmdType.VAR,ValType=ValueType.FLOAT,FloatValue=f};
        if(value is string s)return new(){CmdType=CmdType.VAR,ValType=(ValueType)5,TextValue=s};
        throw new NotSupportedException("Unmeasured literal type");
    }
    private static object Binary(uint opcode,object left,object right)
    {
        if(opcode==8&&left is string ls&&right is string rs)return string.Equals(ls,rs,StringComparison.Ordinal)?1:0;
        if(opcode==16&&left is string l&&right is string r)return l+r;
        Numeric(left);Numeric(right);bool integer=left is int&&right is int;
        if(opcode is 8 or 11 or 12 or 21 or 22)
        {
            if(!integer)throw new NotSupportedException("Original rejects floating operands for this operation");
            int a=(int)left,b=(int)right;
            return opcode switch{8=>a==b?1:0,11=>a<=b?1:0,12=>a>=b?1:0,21=>a&b,22=>a|b,_=>throw new InvalidOperationException()};
        }
        if(opcode==9)return integer?((int)left<(int)right?1:0):(Float(left)<Float(right)?1:0);
        if(opcode==10)return integer?((int)left>(int)right?1:0):(Float(left)>Float(right)?1:0);
        if(opcode==14)return integer?((int)left!=0||(int)right!=0?1:0):(Float(left)!=0||Float(right)!=0?1:0);
        if(integer)
        {
            int a=(int)left,b=(int)right;
            return opcode switch{16=>unchecked(a+b),17=>unchecked(a-b),18=>unchecked(a*b),19=>a/b,_=>throw new NotSupportedException("Unmeasured integer operation")};
        }
        float x=Float(left),y=Float(right);
        float result=opcode switch{16=>x+y,17=>x-y,18=>x*y,19=>x/y,_=>throw new NotSupportedException("Unmeasured float operation")};
        return float.IsNaN(result)?BitConverter.UInt32BitsToSingle(0xffc00000):result;
    }
    public static void Execute(Wa2Script owner,uint opcode)
    {
        var stack=owner.Args;
        // Original cleanup tolerates an already empty operand stack.
        if(opcode==30){if(stack.Count!=0)stack.RemoveAt(stack.Count-1);return;}
        if(stack.Count==0)throw new InvalidDataException("Expression operand underflow");
        if(opcode==23)
        {
            object v=Resolve(owner,stack[^1]);Numeric(v);
            object result=v is int i?(object)unchecked(-i):-(float)v;
            stack[^1]=Literal(result);return;
        }
        if(opcode==25)
        {
            var reference=stack[^1];Assignable(reference);object v=Resolve(owner,reference);Numeric(v);
            Write(owner,reference,v is int i?(object)unchecked(i+1):(float)v+1f);return;
        }
        if(stack.Count<2)throw new InvalidDataException("Expression binary operand underflow");
        var rightOperand=stack[^1];var leftOperand=stack[^2];object right=Resolve(owner,rightOperand);
        if(opcode==27)
        {
            if(leftOperand.CmdType!=CmdType.LOCAL_VAR||right is not int index)throw new NotSupportedException("Unmeasured index operand domain");
            if(index< -1||index>15)throw new NotSupportedException("Unmeasured local element range");
            leftOperand.ValType=(ValueType)index;stack.RemoveAt(stack.Count-1);return;
        }
        if(opcode is 0 or 1 or 2)
        {
            Assignable(leftOperand);
            object result=opcode==0?right:Binary(opcode==1?16u:17u,Resolve(owner,leftOperand),right);
            Write(owner,leftOperand,result);stack.RemoveAt(stack.Count-1);return;
        }
        object left=Resolve(owner,leftOperand);
        if(opcode is 8 or 16 && left is string && right is string)
        {
            var ls=leftOperand.GetTextSource(owner);var rs=rightOperand.GetTextSource(owner);
            if(ls!=null && rs!=null)
            {
                Wa2Var result;
                if(opcode==8)result=Literal(ls.ByteEquals(rs)?1:0);
                else {result=Literal("");result.SetTextSource(JapaneseTextSource.Concat(ls,rs));}
                stack.RemoveRange(stack.Count-2,2);stack.Add(result);return;
            }
        }
        object resultValue=Binary(opcode,left,right);
        stack.RemoveRange(stack.Count-2,2);stack.Add(Literal(resultValue));
    }
}
